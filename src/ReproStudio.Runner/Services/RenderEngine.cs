using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using ReproStudio.Shared;

namespace ReproStudio_Runner.Services;

/// <summary>
/// Outcome of a render attempt: either the live root element, or an error tagged
/// by the phase it happened in (xaml, csharp-compile, or runtime).
/// </summary>
public sealed class RenderResult
{
    public bool Success { get; init; }

    public object? Root { get; init; }

    public string Phase { get; init; } = "xaml";

    public string? Error { get; init; }

    public string? Diagnostic { get; init; }

    public bool IsProbe { get; init; }

    internal Window? ProbeWindow { get; init; }

    internal MethodInfo? ProbeMethod { get; init; }

    public static RenderResult Ok(object root, Window? probeWindow, MethodInfo? probeMethod) =>
        new()
        {
            Success = true,
            Root = root,
            ProbeWindow = probeWindow,
            ProbeMethod = probeMethod,
            IsProbe = probeMethod is not null,
        };

    public static RenderResult Fail(
        string phase, string error, string? diagnostic = null, bool isProbe = false) =>
        new()
        {
            Success = false,
            Phase = phase,
            Error = error,
            Diagnostic = diagnostic ?? error,
            IsProbe = isProbe,
        };
}

/// <summary>
/// Turns a <see cref="Snippet"/> into a live UI tree and resolves its lifecycle
/// methods. Setup runs before attachment. ProbeAsync is invoked separately after
/// the Runner attaches and lays out the root.
/// </summary>
public sealed class RenderEngine
{
    private readonly RoslynCompiler _compiler = new();

    public RenderResult Render(Snippet snippet, Window window)
    {
        ArgumentNullException.ThrowIfNull(snippet);
        ArgumentNullException.ThrowIfNull(window);

        object root;
        try
        {
            root = XamlReader.Load(snippet.Xaml);
        }
#pragma warning disable CA1031 // Arbitrary user XAML: surface any failure as an error instead of crashing.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return RenderResult.Fail("xaml", DescribeException(ex), ex.ToString());
        }

        if (string.IsNullOrWhiteSpace(snippet.CSharp))
        {
            return RenderResult.Ok(root, null, null);
        }

        CompileResult compiled = _compiler.Compile(snippet.CSharp!);
        if (!compiled.Success)
        {
            return RenderResult.Fail("csharp-compile", compiled.Error!);
        }

        try
        {
            LifecycleMethods lifecycle = ResolveLifecycle(compiled.Assembly!);
            if (lifecycle.Probe is not null && root is not FrameworkElement)
            {
                return RenderResult.Fail(
                    "contract",
                    "ProbeAsync requires the XAML root to be a FrameworkElement.",
                    isProbe: true);
            }

            InvokeSetup(lifecycle.Setup, root, window, lifecycle.Probe is not null);
            return RenderResult.Ok(root, window, lifecycle.Probe);
        }
#pragma warning disable CA1031 // Arbitrary user code: surface runtime failures as an error.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Exception actual = Unwrap(ex);
            string phase = ex is ReproContractException ? "contract" : "setup";
            return RenderResult.Fail(
                phase,
                DescribeException(actual),
                actual.ToString(),
                ex is ReproContractException { IsProbeContract: true });
        }
    }

    public async Task RunProbeAsync(RenderResult render, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(render);
        MethodInfo probe = render.ProbeMethod
            ?? throw new InvalidOperationException("The render has no ProbeAsync method.");
        FrameworkElement root = render.Root as FrameworkElement
            ?? throw new InvalidOperationException("The probe has no FrameworkElement root.");
        Window window = render.ProbeWindow
            ?? throw new InvalidOperationException("The probe has no Window.");

        try
        {
            object? value = probe.Invoke(null, new object?[] { root, window, cancellationToken });
            if (value is not Task task)
            {
                throw new InvalidOperationException("ProbeAsync returned null instead of a Task.");
            }

            await task;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
        }
    }

    private static LifecycleMethods ResolveLifecycle(Assembly assembly)
    {
        MethodInfo[] declared = assembly.GetTypes()
            .SelectMany(type => type.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .ToArray();

        MethodInfo[] namedProbes = declared
            .Where(method => method.Name == "ProbeAsync")
            .ToArray();
        MethodInfo? probe = null;
        if (namedProbes.Length > 0)
        {
            if (namedProbes.Length != 1 || !IsProbeMethod(namedProbes[0]))
            {
                throw new ReproContractException(
                    "ProbeAsync must be exactly one non-generic static Task "
                    + "ProbeAsync(FrameworkElement, Window, CancellationToken) method.",
                    isProbeContract: true);
            }

            probe = namedProbes[0];
        }

        MethodInfo[] setups = declared
            .Where(method => method.Name == "Setup" && method.IsStatic)
            .ToArray();
        if (setups.Length > 1)
        {
            throw new ReproContractException(
                $"Expected at most one static Setup method, but found {setups.Length}.",
                isProbeContract: probe is not null);
        }

        MethodInfo? setup = setups.SingleOrDefault();
        if (setup is not null && (setup.IsGenericMethodDefinition || setup.ReturnType != typeof(void)))
        {
            throw new ReproContractException(
                "Setup must be a non-generic static void method.",
                isProbeContract: probe is not null);
        }

        return new LifecycleMethods(setup, probe);
    }

    private static bool IsProbeMethod(MethodInfo method)
    {
        ParameterInfo[] parameters = method.GetParameters();
        return method.IsStatic
            && !method.IsGenericMethodDefinition
            && method.ReturnType == typeof(Task)
            && parameters.Length == 3
            && parameters[0].ParameterType == typeof(FrameworkElement)
            && parameters[1].ParameterType == typeof(Window)
            && parameters[2].ParameterType == typeof(CancellationToken);
    }

    private static void InvokeSetup(
        MethodInfo? setup, object root, Window window, bool isProbe)
    {
        if (setup is null)
        {
            return;
        }

        ParameterInfo[] parameters = setup.GetParameters();
        var args = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            Type parameterType = parameters[i].ParameterType;
            if (parameterType.IsInstanceOfType(window))
            {
                args[i] = window;
            }
            else if (parameterType.IsInstanceOfType(root))
            {
                args[i] = root;
            }
            else
            {
                throw new ReproContractException(
                    $"Setup parameter '{parameters[i].Name}' ({parameterType.Name}) "
                    + "must accept the parsed XAML root or the Runner Window.",
                    isProbeContract: isProbe);
            }
        }

        try
        {
            setup.Invoke(null, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
        }
    }

    private static Exception Unwrap(Exception ex) =>
        ex is TargetInvocationException { InnerException: not null } invocation
            ? invocation.InnerException!
            : ex;

    private sealed record LifecycleMethods(
        MethodInfo? Setup,
        MethodInfo? Probe);

    private sealed class ReproContractException : Exception
    {
        public ReproContractException(string message, bool isProbeContract = false)
            : base(message)
        {
            IsProbeContract = isProbeContract;
        }

        public bool IsProbeContract { get; }
    }

    public static string DescribeException(Exception ex)
    {
        string message = string.IsNullOrWhiteSpace(ex.Message) ? "(no message)" : ex.Message;
        return $"{ex.GetType().FullName} (HRESULT 0x{ex.HResult:X8}): {message}";
    }
}
