namespace WheelWizard.ApplicationLifecycle;

/// <summary>Asks for a new Bozo Wizard to start once this one has closed.</summary>
public static class ApplicationRestart
{
    public static bool IsRequested { get; set; }
}
