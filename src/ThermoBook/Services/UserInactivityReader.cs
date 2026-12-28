using System.Runtime.InteropServices;

namespace ThermoBook.Services;

/// <summary>Lê o tempo contínuo de inatividade de teclado e mouse via <c>GetLastInputInfo</c> (user32.dll), sem driver nem privilégios elevados.</summary>
internal static partial class UserInactivityReader
{
    /// <summary>Calcula o tempo decorrido entre <paramref name="lastInputTick32"/> e <paramref name="nowTick32"/> tratando wraparound de 32 bits.</summary>
    internal static TimeSpan ComputeIdleDuration(uint nowTick32, uint lastInputTick32)
    {
        uint elapsedMs = unchecked(nowTick32 - lastInputTick32);
        return TimeSpan.FromMilliseconds(elapsedMs);
    }

    /// <summary>Lê o tempo contínuo de inatividade do usuário; devolve null se a chamada Win32 falhar.</summary>
    public static TimeSpan? ReadIdleDuration()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info))
            return null;
        return ComputeIdleDuration(unchecked((uint)Environment.TickCount), info.Time);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo plii);
}
