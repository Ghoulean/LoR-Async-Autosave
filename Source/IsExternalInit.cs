namespace System.Runtime.CompilerServices
{
    // Polyfill so C# 9 records and init-only setters compile against net472.
    internal static class IsExternalInit
    {
    }
}
