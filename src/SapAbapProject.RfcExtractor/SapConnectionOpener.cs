using System.Reflection;
using System.Runtime.ExceptionServices;
using SapNwRfc;

namespace SapAbapProject.RfcExtractor;

/// <summary>
/// Opens a <see cref="SapConnection"/> with extra NW RFC logon parameters that
/// <see cref="SapConnectionParameters"/> does not expose. It replays what
/// <see cref="SapConnection.Connect"/> does internally (ToInterop →
/// OpenConnection → store handle → ThrowOnError) with the additional
/// parameters appended. If the SapNwRfc internals ever change shape, it falls
/// back to the regular <see cref="SapConnection.Connect"/>.
/// </summary>
internal static class SapConnectionOpener
{
    /// <summary>
    /// Lets the RFC SDK fetch function and type metadata in a single round trip
    /// (RFC_METADATA_GET) instead of one DDIC lookup per nested structure. On the
    /// target systems this cut first-call metadata loads from seconds to a
    /// fraction of a second. Backends without support ignore it (SAP Note 1456826).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> DefaultExtraParameters =
        new Dictionary<string, string> { ["USE_REPOSITORY_ROUNDTRIP_OPTIMIZATION"] = "1" };

    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly Assembly SapNwRfcAssembly = typeof(SapConnection).Assembly;
    private static readonly FieldInfo? ParametersField = typeof(SapConnection).GetField("_parameters", InstanceFlags);
    private static readonly FieldInfo? InteropField = typeof(SapConnection).GetField("_interop", InstanceFlags);
    private static readonly FieldInfo? HandleField = typeof(SapConnection).GetField("_rfcConnectionHandle", InstanceFlags);
    private static readonly Type? ParameterType = SapNwRfcAssembly.GetType("SapNwRfc.Internal.Interop.RfcConnectionParameter");
    private static readonly FieldInfo? ParameterNameField = ParameterType?.GetField("Name", InstanceFlags);
    private static readonly FieldInfo? ParameterValueField = ParameterType?.GetField("Value", InstanceFlags);
    private static readonly MethodInfo? ToInteropMethod = SapNwRfcAssembly
        .GetType("SapNwRfc.Internal.Interop.SapConnectionParametersExtensions")
        ?.GetMethod("ToInterop", StaticFlags)
        ?.MakeGenericMethod(typeof(SapConnectionParameters));
    private static readonly MethodInfo? OpenConnectionMethod = InteropField?.FieldType.GetMethod("OpenConnection", InstanceFlags);
    private static readonly MethodInfo? ThrowOnErrorMethod = SapNwRfcAssembly
        .GetType("SapNwRfc.Internal.Interop.RfcErrorInfoExtensions")
        ?.GetMethod("ThrowOnError", StaticFlags);

    private static bool IsSupported =>
        ParametersField is not null && InteropField is not null && HandleField is not null &&
        ParameterType is not null && ParameterNameField is not null && ParameterValueField is not null &&
        ToInteropMethod is not null && OpenConnectionMethod is not null && ThrowOnErrorMethod is not null;

    /// <summary>
    /// Connects <paramref name="connection"/>, adding <paramref name="extraParameters"/>
    /// to the logon parameters when possible. Throws the same SapException types
    /// as <see cref="SapConnection.Connect"/>.
    /// </summary>
    public static void Connect(SapConnection connection, IReadOnlyDictionary<string, string> extraParameters)
    {
        if (extraParameters.Count == 0 || !IsSupported)
        {
            connection.Connect();
            return;
        }

        object?[] openArguments;
        object interop;
        try
        {
            var baseParameters = (Array)ToInteropMethod!.Invoke(null, [ParametersField!.GetValue(connection)])!;
            var parameters = Array.CreateInstance(ParameterType!, baseParameters.Length + extraParameters.Count);
            Array.Copy(baseParameters, parameters, baseParameters.Length);

            var index = baseParameters.Length;
            foreach (var pair in extraParameters)
            {
                var parameter = Activator.CreateInstance(ParameterType!)!;
                ParameterNameField!.SetValue(parameter, pair.Key);
                ParameterValueField!.SetValue(parameter, pair.Value);
                parameters.SetValue(parameter, index++);
            }

            interop = InteropField!.GetValue(connection)!;
            openArguments = [parameters, (uint)parameters.Length, null];
        }
        catch (Exception ex) when (ex is TargetInvocationException or ArgumentException or InvalidCastException or MemberAccessException)
        {
            // Internals did not match what we expect: use the public path.
            connection.Connect();
            return;
        }

        try
        {
            var handle = (IntPtr)OpenConnectionMethod!.Invoke(interop, openArguments)!;
            HandleField!.SetValue(connection, handle);
            ThrowOnErrorMethod!.Invoke(null, [openArguments[2], null]);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
