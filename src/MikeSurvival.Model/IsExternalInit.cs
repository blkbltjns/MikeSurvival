// netstandard2.1 has no IsExternalInit type; `init` accessors and records need it.
// This assembly-wide shim enables init-only properties and C# 9/10 records in MikeSurvival.Model.
namespace System.Runtime.CompilerServices;

internal static class IsExternalInit
{
}
