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

    public ReproContext? Context { get; init; }

    internal MethodInfo? ProbeMethod { get; init; }

    public static RenderResult Ok(object root, ReproContext? context, MethodInfo? probeMethod) =>
        new()
        {
            Success = true,
            Root = root,
            Context = context,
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
            ReproContext? context = null;
            if (lifecycle.UsesContext)
            {
                if (root is not FrameworkElement element)
                {
                    return RenderResult.Fail(
                        "contract",
                        "Setup(ReproContext) and ProbeAsync require the XAML root to be a FrameworkElement.",
                        isProbe: lifecycle.Probe is not null);
                }

                context = new ReproContext(element, window, snippet.RequestId);
            }

            InvokeSetup(lifecycle.Setup, root, window, context);
            return RenderResult.Ok(root, context, lifecycle.Probe);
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
        ReproContext context = render.Context
            ?? throw new InvalidOperationException("The probe has no ReproContext.");

        try
        {
            object? value = probe.Invoke(null, new object?[] { context, cancellationToken });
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
                    + "ProbeAsync(ReproContext, CancellationToken) method.",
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
        if (setup is not null && setup.ReturnType != typeof(void))
        {
            throw new ReproContractException(
                "Setup must return void.",
                isProbeContract: probe is not null);
        }

        bool setupUsesContext = setup is not null
            && setup.GetParameters() is [ParameterInfo parameter]
            && parameter.ParameterType == typeof(ReproContext);
        return new LifecycleMethods(setup, probe, setupUsesContext || probe is not null);
    }

    private static bool IsProbeMethod(MethodInfo method)
    {
        ParameterInfo[] parameters = method.GetParameters();
        return method.IsStatic
            && !method.IsGenericMethodDefinition
            && method.ReturnType == typeof(Task)
            && parameters.Length == 2
            && parameters[0].ParameterType == typeof(ReproContext)
            && parameters[1].ParameterType == typeof(CancellationToken);
    }

    private static void InvokeSetup(
        MethodInfo? setup, object root, Window window, ReproContext? context)
    {
        if (setup is null)
        {
            return;
        }

        ParameterInfo[] parameters = setup.GetParameters();
        object?[] args;
        if (parameters is [ParameterInfo parameter]
            && parameter.ParameterType == typeof(ReproContext))
        {
            args = new object?[] { context };
        }
        else
        {
            args = new object?[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                Type parameterType = parameters[i].ParameterType;
                args[i] = parameterType.IsInstanceOfType(window) ? window
                    : parameterType.IsInstanceOfType(root) ? root
                    : null;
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
        MethodInfo? Probe,
        bool UsesContext);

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
