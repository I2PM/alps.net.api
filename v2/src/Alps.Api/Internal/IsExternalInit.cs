#if !NET5_0_OR_GREATER
namespace System.Runtime.CompilerServices
{
    /// <summary>What the compiler needs for records; .NET Framework and .NET Standard do not have it.</summary>
    internal static class IsExternalInit
    {
    }
}
#endif
