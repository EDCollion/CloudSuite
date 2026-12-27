[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows7.0")]
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("Cosmoteer")]
namespace System.Runtime.CompilerServices;
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
internal sealed class IgnoresAccessChecksToAttribute(string name) : Attribute
{
    public string AssemblyName { get; } = name;
}
