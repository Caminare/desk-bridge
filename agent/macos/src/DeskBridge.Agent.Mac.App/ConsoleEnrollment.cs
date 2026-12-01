using DeskBridge.Agent.Core.Enrollment;

namespace DeskBridge.Agent.Mac.App;

internal sealed record EnrollmentOutcome(EnrollmentTarget Target, EnrollmentResult.Enrolled Credentials, string Name);

/// <summary>
/// Enrollment in the terminal: the link comes from <c>--enroll</c> or is asked for, the name defaults to the Mac's.
/// Used only when there is a terminal; a background agent that isn't enrolled stops and says how to enroll.
/// </summary>
internal static class ConsoleEnrollment
{
    public static async Task<EnrollmentOutcome?> RunAsync(
        EnrollmentClient client, string? link, string? name, string defaultName, string? previousHostId, Action<string> log, CancellationToken ct)
    {
        bool interactive = !Console.IsInputRedirected;
        for (int attempt = 0; attempt < 5 && !ct.IsCancellationRequested; attempt++)
        {
            if (string.IsNullOrWhiteSpace(link))
            {
                if (!interactive) return null;
                Console.Out.WriteLine("In the DeskBridge web app, open the Host tab, choose \"Add a PC\" and paste the link here:");
                link = await ReadLineAsync(ct).ConfigureAwait(false);
                if (link is null) return null;
            }
            string? code = null;
            if (!EnrollmentInput.TryParse(link, null, out _, out _) && interactive && !link.Contains("/enroll/", StringComparison.OrdinalIgnoreCase))
            {
                Console.Out.WriteLine("Enrollment code (8 characters, like K7QM-4TXP):");
                code = await ReadLineAsync(ct).ConfigureAwait(false);
            }
            if (!EnrollmentInput.TryParse(link, code, out EnrollmentTarget? target, out string? error))
            {
                log(error ?? "That link is not valid.");
                link = null;
                continue;
            }
            if (name is null && interactive)
            {
                Console.Out.WriteLine($"Name shown on your phone [{defaultName}]:");
                string? typed = await ReadLineAsync(ct).ConfigureAwait(false);
                name = string.IsNullOrWhiteSpace(typed) ? defaultName : typed.Trim();
            }
            string chosen = string.IsNullOrWhiteSpace(name) ? defaultName : name.Trim();
            EnrollmentResult result = await client.EnrollAsync(target!, chosen, previousHostId, ct).ConfigureAwait(false);
            switch (result)
            {
                case EnrollmentResult.Enrolled ok:
                    return new EnrollmentOutcome(target!, ok, chosen);
                case EnrollmentResult.Failed failed:
                    log(failed.Message);
                    break;
            }
            // A used or expired code can't be retried; ask for a new link.
            link = null;
        }
        return null;
    }

    private static async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        try
        {
            return await Console.In.ReadLineAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }
}
