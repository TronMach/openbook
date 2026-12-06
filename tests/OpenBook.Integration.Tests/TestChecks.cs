namespace OpenBook.Integration.Tests;

/// <summary>Files for scanned checks in tests.</summary>
public static class TestChecks
{
    /// <summary>
    /// A "photo" of a check, different every time: the same file uploaded again is refused (L21 K6), so each test upload
    /// needs its own bytes. None of them hold an account number, so finding one anywhere means OpenBook wrote it.
    /// </summary>
    public static byte[] Photo() => [0xFF, 0xD8, 0xFF, 0xE0, .. Guid.NewGuid().ToByteArray()];
}
