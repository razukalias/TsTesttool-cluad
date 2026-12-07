using System.Runtime.CompilerServices;
using Microsoft.Playwright;

namespace LoadTestingTool.Execution;

/// <summary>
/// The pop-ups a page opens with alert, confirm and prompt ("Are you sure…?" with OK and Cancel). Without a handler the browser driver would press Cancel, so a confirm would never
/// go through. Here every pop-up is answered: with what <c>AnswerDialog(...)</c> in the script said for the next one, or else with OK.
/// </summary>
public static class BrowserDialogs
{
    private static readonly ConditionalWeakTable<IBrowserContext, Plan> Plans = new();

    private sealed class Plan { public readonly Queue<(bool Accept, string? Text)> Answers = new(); public Action<IDialog, bool>? Seen; public bool Installed; }

    /// <summary>The answer for the next pop-up (the script line <c>AnswerDialog(false);</c> comes before the click that opens it).</summary>
    public static void Answer(IBrowserContext context, bool accept, string? text) { var plan = Plans.GetOrCreateValue(context); lock (plan) plan.Answers.Enqueue((accept, text)); }

    /// <summary>Answers the pop-ups of every page of the context (once per context). <paramref name="unplanned"/> is told about a pop-up nobody planned an answer for (the recorder turns it into an action).</summary>
    public static void Install(IBrowserContext context, Action<IDialog, bool>? unplanned = null)
    {
        var plan = Plans.GetOrCreateValue(context);
        lock (plan) { if (unplanned is not null) plan.Seen = unplanned; if (plan.Installed) return; plan.Installed = true; }
        void Hook(IPage page) => page.Dialog += async (_, dialog) =>
        {
            (bool Accept, string? Text) answer = (true, null); bool planned = false;
            lock (plan) { if (plan.Answers.Count > 0) { answer = plan.Answers.Dequeue(); planned = true; } }
            try
            {
                if (!planned && plan.Seen is { } seen) seen(dialog, answer.Accept);
                if (answer.Accept) await dialog.AcceptAsync(answer.Text); else await dialog.DismissAsync();
            }
            catch (PlaywrightException) { }
        };
        foreach (var page in context.Pages) Hook(page);
        context.Page += (_, page) => Hook(page);
    }
}
