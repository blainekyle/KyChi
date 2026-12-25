using System.Runtime.InteropServices;
using KyChi.Host;

namespace KyChi;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\KyChi_Launcher_SingleInstance_Mutex";
    private const string WakeupEventName = @"Local\KyChi_Launcher_Wakeup_Event";

    [STAThread]
    private static void Main()
    {
        using var wakeupEvent = new EventWaitHandle(
            initialState: false,
            mode: EventResetMode.AutoReset,
            name: WakeupEventName);

        using var singleInstanceMutex = new Mutex(
            initiallyOwned: true,
            name: SingleInstanceMutexName,
            createdNew: out var isFirstInstance);

        if (!isFirstInstance)
        {
            // Signal the existing KyChi instance (even if sleeping in background listener mode) to restore its UI
            wakeupEvent.Set();
            return;
        }

        ApplicationConfiguration.Initialize();

        using var context = new LauncherApplicationContext(wakeupEvent);

        void HandleTerminationSignal(PosixSignalContext sigCtx)
        {
            sigCtx.Cancel = true;
            context.RequestShutdownFromSignal();
        }

        using var sigInt = PosixSignalRegistration.Create(PosixSignal.SIGINT, HandleTerminationSignal);
        using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, HandleTerminationSignal);

        Application.Run(context);
    }
}
