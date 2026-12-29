using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ThermoBook.Services;

/// <summary>Estado efetivo de atividade do sistema usado para coordenar coleta de sensores e timers.</summary>
internal enum SystemActivityMode
{
    /// <summary>Tela ativa e sessão desbloqueada: coleta e timers da interface rodam normalmente.</summary>
    Active,
    /// <summary>Tela desligada ou sessão bloqueada: interface pausada e coleta reduzida ou pausada.</summary>
    Idle,
    /// <summary>Sistema em suspensão: coleta e timers pausados e histórico descarregado em disco.</summary>
    Suspended,
}

/// <summary>
/// Máquina de estados pura que combina tela desligada, sessão bloqueada e suspensão
/// no modo efetivo (<see cref="SystemActivityMode"/>).
/// </summary>
internal sealed class SystemActivityPolicy
{
    private readonly object _gate = new();
    private bool _displayOff;
    private bool _sessionLocked;
    private bool _suspended;

    public bool DisplayOff { get { lock (_gate) return _displayOff; } }
    public bool SessionLocked { get { lock (_gate) return _sessionLocked; } }
    public bool Suspended { get { lock (_gate) return _suspended; } }
    public SystemActivityMode Mode { get { lock (_gate) return ComputeMode(_displayOff, _sessionLocked, _suspended); } }

    /// <summary>Calcula o modo efetivo a partir das flags de atividade do sistema.</summary>
    public static SystemActivityMode ComputeMode(bool displayOff, bool sessionLocked, bool suspended) =>
        suspended ? SystemActivityMode.Suspended
        : (displayOff || sessionLocked) ? SystemActivityMode.Idle
        : SystemActivityMode.Active;

    /// <summary>Indica se algum recurso em segundo plano (histórico, resfriamento, modo automático ou alertas de GPU, RAM e bateria) precisa de leituras sem UI.</summary>
    public static bool NeedsBackgroundSensors(Settings settings) =>
        settings.History || settings.AutoCool || settings.Auto is { Enabled: true }
        || settings.GpuAlertCelsius is not null
        || settings.RamAlertPercent is not null
        || settings.LowBatteryAlertPercent is not null;

    /// <summary>Indica se o <see cref="SensorService"/> deve ficar completamente pausado no modo e nas configurações atuais.</summary>
    public static bool ShouldPauseSensors(Settings settings, SystemActivityMode mode) => mode switch
    {
        SystemActivityMode.Suspended => true,
        SystemActivityMode.Idle => !NeedsBackgroundSensors(settings),
        _ => false,
    };

    /// <summary>Mapeia eventos de troca de sessão do Windows para bloqueado (true), desbloqueado (false) ou irrelevante (null).</summary>
    public static bool? SessionSwitchToLocked(SessionSwitchReason reason) => reason switch
    {
        SessionSwitchReason.SessionLock
            or SessionSwitchReason.ConsoleDisconnect
            or SessionSwitchReason.RemoteDisconnect => true,
        SessionSwitchReason.SessionUnlock
            or SessionSwitchReason.ConsoleConnect
            or SessionSwitchReason.RemoteConnect => false,
        _ => null,
    };

    /// <summary>Interpreta o valor de <c>GUID_CONSOLE_DISPLAY_STATE</c>: 0 = desligado; 1 = ligado; 2 = esmaecido.</summary>
    public static bool IsDisplayOffState(uint consoleDisplayState) => consoleDisplayState == 0;

    public bool SetDisplayOff(bool displayOff, out SystemActivityMode previous, out SystemActivityMode current)
    {
        lock (_gate)
        {
            previous = ComputeMode(_displayOff, _sessionLocked, _suspended);
            _displayOff = displayOff;
            current = ComputeMode(_displayOff, _sessionLocked, _suspended);
            return current != previous;
        }
    }

    public bool SetSessionLocked(bool sessionLocked, out SystemActivityMode previous, out SystemActivityMode current)
    {
        lock (_gate)
        {
            previous = ComputeMode(_displayOff, _sessionLocked, _suspended);
            _sessionLocked = sessionLocked;
            current = ComputeMode(_displayOff, _sessionLocked, _suspended);
            return current != previous;
        }
    }

    public bool SetSuspended(bool suspended, out SystemActivityMode previous, out SystemActivityMode current)
    {
        lock (_gate)
        {
            previous = ComputeMode(_displayOff, _sessionLocked, _suspended);
            _suspended = suspended;
            current = ComputeMode(_displayOff, _sessionLocked, _suspended);
            return current != previous;
        }
    }
}

/// <summary>
/// Monitora plano de energia ativo, estado da tela (<c>GUID_CONSOLE_DISPLAY_STATE</c>),
/// suspensão/retomada (<c>WM_POWERBROADCAST</c>) e bloqueio de sessão (<see cref="SystemEvents.SessionSwitch"/>)
/// por meio de uma única janela invisível (<see cref="NativeWindow"/>).
/// </summary>
internal sealed class SystemActivityMonitor : IDisposable
{
    internal const int WM_POWERBROADCAST = 0x0218;
    internal const int PBT_APMSUSPEND = 0x0004;
    internal const int PBT_APMRESUMESUSPEND = 0x0007;
    internal const int PBT_APMPOWERSTATUSCHANGE = 0x000A;
    internal const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    internal const int PBT_POWERSETTINGCHANGE = 0x8013;

    private readonly SystemActivityPolicy _policy = new();
    private readonly Action _onPlanChanged;
    private readonly Action<SystemActivityMode, SystemActivityMode> _onModeChanged;
    private readonly Action? _onPowerStatusChanged;
    private readonly Action<bool>? _onSessionLockChanged;
    private readonly Func<Guid> _getActivePlan;
    private readonly ActivityWindow? _window;
    private IntPtr _planRegistration;
    private IntPtr _displayRegistration;
    private Guid _plan;
    private int _disposed;

    public SystemActivityMode Mode => _policy.Mode;
    public bool DisplayOff => _policy.DisplayOff;
    public bool SessionLocked => _policy.SessionLocked;
    public bool Suspended => _policy.Suspended;

    public SystemActivityMonitor(
        Action onPlanChanged,
        Action<SystemActivityMode, SystemActivityMode> onModeChanged,
        Action? onPowerStatusChanged = null,
        Action<bool>? onSessionLockChanged = null)
        : this(onPlanChanged, onModeChanged, PowerService.ActivePlan, createWindow: true, onPowerStatusChanged, onSessionLockChanged)
    {
    }

    /// <summary>Só nos testes: cria o coordenador sem abrir <see cref="NativeWindow"/> nem chamar P/Invoke.</summary>
    internal SystemActivityMonitor(
        Action onPlanChanged,
        Action<SystemActivityMode, SystemActivityMode> onModeChanged,
        Func<Guid> getActivePlan,
        bool createWindow,
        Action? onPowerStatusChanged = null,
        Action<bool>? onSessionLockChanged = null)
    {
        _onPlanChanged = onPlanChanged;
        _onModeChanged = onModeChanged;
        _onPowerStatusChanged = onPowerStatusChanged;
        _onSessionLockChanged = onSessionLockChanged;
        _getActivePlan = getActivePlan;
        _plan = _getActivePlan();

        if (!createWindow) return;

        _window = new ActivityWindow(HandlePowerBroadcast);
        _planRegistration = PowerService.RegisterPlanChange(_window.Handle);
        _displayRegistration = PowerService.RegisterConsoleDisplayState(_window.Handle);
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e) => HandleSessionSwitch(e.Reason);

    internal void HandleSessionSwitch(SessionSwitchReason reason)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (SystemActivityPolicy.SessionSwitchToLocked(reason) is not { } locked) return;
        bool wasLocked = _policy.SessionLocked;
        bool modeChanged = _policy.SetSessionLocked(locked, out var previous, out var current);
        if (modeChanged)
            _onModeChanged(previous, current);
        if (wasLocked != locked)
            _onSessionLockChanged?.Invoke(locked);
    }

    private void HandlePowerBroadcast(int wParam, IntPtr lParam)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (wParam == PBT_POWERSETTINGCHANGE)
        {
            if (lParam == IntPtr.Zero) return;
            var header = Marshal.PtrToStructure<PowerBroadcastSettingHeader>(lParam);
            uint? uintData = header.DataLength >= sizeof(uint)
                ? (uint)Marshal.ReadInt32(lParam, Marshal.SizeOf<PowerBroadcastSettingHeader>())
                : null;
            HandlePowerBroadcastEvent(wParam, header.PowerSetting, uintData);
            return;
        }
        HandlePowerBroadcastEvent(wParam, settingGuid: null, uintData: null);
    }

    internal void HandlePowerBroadcastEvent(int wParam, Guid? settingGuid = null, uint? uintData = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        switch (wParam)
        {
            case PBT_APMSUSPEND:
                if (_policy.SetSuspended(true, out var prevSusp, out var currSusp))
                    _onModeChanged(prevSusp, currSusp);
                break;

            case PBT_APMPOWERSTATUSCHANGE:
                _onPowerStatusChanged?.Invoke();
                break;

            case PBT_APMRESUMEAUTOMATIC:
            case PBT_APMRESUMESUSPEND:
                if (_policy.SetSuspended(false, out var prevRes, out var currRes))
                    _onModeChanged(prevRes, currRes);
                _onPowerStatusChanged?.Invoke();
                break;

            case PBT_POWERSETTINGCHANGE when settingGuid == PowerService.ActivePowerScheme:
                {
                    // Só reage a troca de plano de verdade: o aviso também chega ao registrar e quando o próprio app reativa o plano (Commit), o que daria laço.
                    var plan = _getActivePlan();
                    if (plan != _plan)
                    {
                        _plan = plan;
                        _onPlanChanged();
                    }
                    break;
                }

            case PBT_POWERSETTINGCHANGE when settingGuid == PowerService.ConsoleDisplayState && uintData is { } state:
                if (_policy.SetDisplayOff(SystemActivityPolicy.IsDisplayOffState(state), out var prevDisp, out var currDisp))
                    _onModeChanged(prevDisp, currDisp);
                break;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_window is null) return;

        SystemEvents.SessionSwitch -= OnSessionSwitch;

        var planReg = Interlocked.Exchange(ref _planRegistration, IntPtr.Zero);
        if (planReg != IntPtr.Zero) PowerService.UnregisterPowerSetting(planReg);

        var displayReg = Interlocked.Exchange(ref _displayRegistration, IntPtr.Zero);
        if (displayReg != IntPtr.Zero) PowerService.UnregisterPowerSetting(displayReg);

        _window.DestroyHandle();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerBroadcastSettingHeader
    {
        public Guid PowerSetting;
        public uint DataLength;
    }

    private sealed class ActivityWindow : NativeWindow
    {
        private readonly Action<int, IntPtr> _onPowerBroadcast;

        public ActivityWindow(Action<int, IntPtr> onPowerBroadcast)
        {
            _onPowerBroadcast = onPowerBroadcast;
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_POWERBROADCAST)
                _onPowerBroadcast((int)m.WParam, m.LParam);
            base.WndProc(ref m);
        }
    }
}
