namespace WheelWizard.Diagnostics;

public static class DiagnosticsExtensions
{
    public static IServiceCollection AddDiagnostics(this IServiceCollection services)
    {
        services.AddSingleton<IProblemReport, ProblemReport>();
        return services;
    }
}
