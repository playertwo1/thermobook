using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ThermoBook.Services;

/// <summary>
/// Leitor compartilhado de snapshot de processos via <c>NtQuerySystemInformation(SystemProcessInformation)</c>
/// com buffer reutilizável via <see cref="ArrayPool{T}.Shared"/>. Substitui <c>Process.GetProcesses()</c> e chamadas
/// por processo em uma única transição de kernel por amostra.
/// </summary>
internal sealed partial class ProcessSnapshotReader
{
    internal const int SystemProcessInformation = 5;
    internal const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    internal const int InitialBufferSize = 256 * 1024;
    internal const int BufferHeadroom = 64 * 1024;
    internal const int MaxBufferSize = 64 * 1024 * 1024;
    internal const int MaxRetries = 8;

    internal delegate int NtQuerySystemInformationDelegate(
        int systemInformationClass,
        IntPtr systemInformation,
        int systemInformationLength,
        out int returnLength);

    public static ProcessSnapshotReader Shared { get; } = new();

    private readonly NtQuerySystemInformationDelegate _query;
    private int _lastBufferSize;

    public ProcessSnapshotReader()
        : this(NtQuerySystemInformation, InitialBufferSize)
    {
    }

    internal ProcessSnapshotReader(NtQuerySystemInformationDelegate query, int initialBufferSize = InitialBufferSize)
    {
        _query = query;
        _lastBufferSize = Math.Clamp(initialBufferSize, 4096, MaxBufferSize);
    }

    internal static unsafe int SystemProcessInformationSize => sizeof(SYSTEM_PROCESS_INFORMATION);

    /// <summary>Lê métricas completas (CPU, memória e I/O) dos processos com PID maior que 4.</summary>
    public List<ProcRaw> ReadMetrics() =>
        ReadSnapshot(static (buffer, length) => ParseMetrics(buffer, length), static () => []);

    /// <summary>Lê apenas os nomes dos processos (sem ".exe") caminhando o mesmo buffer sem calcular métricas.</summary>
    public List<string> ReadProcessNames() =>
        ReadSnapshot(static (buffer, length) => ParseProcessNames(buffer, length), static () => []);

    private T ReadSnapshot<T>(Func<IntPtr, int, T> parse, Func<T> empty)
    {
        int bufferSize = Math.Clamp(Volatile.Read(ref _lastBufferSize), 4096, MaxBufferSize);

        for (int attempt = 0; attempt < MaxRetries; attempt++)
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(bufferSize);
            try
            {
                int status;
                int returnLength;
                unsafe
                {
                    fixed (byte* ptr = rented)
                    {
                        status = _query(SystemProcessInformation, (IntPtr)ptr, rented.Length, out returnLength);
                        if (status >= 0)
                        {
                            int validLength = Math.Min(returnLength, rented.Length);
                            if (validLength <= 0)
                                return empty();

                            long remembered = Math.Min((long)validLength + BufferHeadroom, MaxBufferSize);
                            Volatile.Write(ref _lastBufferSize, (int)Math.Max(remembered, 4096));
                            return parse((IntPtr)ptr, validLength);
                        }
                    }
                }

                if (status != StatusInfoLengthMismatch)
                    return empty();

                if (rented.Length >= MaxBufferSize)
                    return empty();

                long hinted = returnLength > 0 ? (long)returnLength + BufferHeadroom : 0;
                long doubled = (long)rented.Length * 2;
                long nextSize = Math.Min(Math.Max(hinted, doubled), MaxBufferSize);
                if (nextSize <= rented.Length)
                    return empty();

                bufferSize = (int)nextSize;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                return empty();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        return empty();
    }

    internal static unsafe List<ProcRaw> ParseMetrics(IntPtr buffer, int length) =>
        ParseMetrics((byte*)buffer, length);

    internal static unsafe List<string> ParseProcessNames(IntPtr buffer, int length) =>
        ParseProcessNames((byte*)buffer, length);

    internal static unsafe List<ProcRaw> ParseMetrics(byte* buffer, int length)
    {
        var list = new List<ProcRaw>(256);
        int entrySize = sizeof(SYSTEM_PROCESS_INFORMATION);
        if (buffer is null || length < entrySize)
            return list;

        nuint baseAddr = (nuint)buffer;
        nuint endAddr = baseAddr + (nuint)length;
        if (endAddr < baseAddr)
            return list;

        int offset = 0;
        while (offset >= 0 && length - offset >= entrySize)
        {
            SYSTEM_PROCESS_INFORMATION* entry = (SYSTEM_PROCESS_INFORMATION*)(buffer + offset);

            long rawPid = entry->UniqueProcessId.ToInt64();
            if (rawPid > 4 && rawPid <= int.MaxValue && TryReadProcessName(entry->ImageName, baseAddr, endAddr, out string name))
            {
                long cpu = unchecked(entry->KernelTime + entry->UserTime);
                ulong ws = (ulong)entry->WorkingSetSize;
                long mem = ws > (ulong)long.MaxValue ? long.MaxValue : (long)ws;
                ulong io = unchecked(entry->ReadTransferCount + entry->WriteTransferCount);
                list.Add(new ProcRaw((int)rawPid, name, cpu, mem, io));
            }

            uint nextOffset = entry->NextEntryOffset;
            if (nextOffset == 0 || nextOffset < (uint)entrySize || nextOffset > (uint)(length - offset))
                break;

            offset += (int)nextOffset;
        }

        return list;
    }

    internal static unsafe List<string> ParseProcessNames(byte* buffer, int length)
    {
        var list = new List<string>(256);
        int entrySize = sizeof(SYSTEM_PROCESS_INFORMATION);
        if (buffer is null || length < entrySize)
            return list;

        nuint baseAddr = (nuint)buffer;
        nuint endAddr = baseAddr + (nuint)length;
        if (endAddr < baseAddr)
            return list;

        int offset = 0;
        while (offset >= 0 && length - offset >= entrySize)
        {
            SYSTEM_PROCESS_INFORMATION* entry = (SYSTEM_PROCESS_INFORMATION*)(buffer + offset);

            long rawPid = entry->UniqueProcessId.ToInt64();
            if (rawPid > 4 && rawPid <= int.MaxValue && TryReadProcessName(entry->ImageName, baseAddr, endAddr, out string name))
                list.Add(name);

            uint nextOffset = entry->NextEntryOffset;
            if (nextOffset == 0 || nextOffset < (uint)entrySize || nextOffset > (uint)(length - offset))
                break;

            offset += (int)nextOffset;
        }

        return list;
    }

    internal static ReadOnlySpan<char> StripExeSuffix(ReadOnlySpan<char> name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    private static unsafe bool TryReadProcessName(UNICODE_STRING imageName, nuint baseAddr, nuint endAddr, out string name)
    {
        name = string.Empty;
        if (imageName.Length == 0 || (imageName.Length & 1) != 0 || imageName.Buffer == IntPtr.Zero)
            return false;

        nuint nameAddr = (nuint)imageName.Buffer;
        if (nameAddr < baseAddr || nameAddr > endAddr || (endAddr - nameAddr) < imageName.Length)
            return false;

        var span = StripExeSuffix(new ReadOnlySpan<char>((char*)nameAddr, imageName.Length / 2));
        if (span.IsEmpty)
            return false;

        name = new string(span);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UNICODE_STRING
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SYSTEM_PROCESS_INFORMATION
    {
        public uint NextEntryOffset;
        public uint NumberOfThreads;
        public long WorkingSetPrivateSize;
        public uint HardFaultCount;
        public uint NumberOfThreadsHighWatermark;
        public ulong CycleTime;
        public long CreateTime;
        public long UserTime;
        public long KernelTime;
        public UNICODE_STRING ImageName;
        public int BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
        public uint HandleCount;
        public uint SessionId;
        public UIntPtr UniqueProcessKey;
        public UIntPtr PeakVirtualSize;
        public UIntPtr VirtualSize;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivatePageCount;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtQuerySystemInformation(
        int systemInformationClass,
        IntPtr systemInformation,
        int systemInformationLength,
        out int returnLength);
}
