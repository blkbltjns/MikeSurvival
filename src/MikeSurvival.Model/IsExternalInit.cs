// netstandard2.1 has no IsExternalInit type; `init` accessors need it.
// This shim enables init-only properties in this library.
namespace System.Runtime.CompilerServices;

internal static class IsExternalInit
{
}
