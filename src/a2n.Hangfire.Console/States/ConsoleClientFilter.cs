using Hangfire.Client;

namespace Hangfire.Console.States;

/// <summary>
/// Client filter that marks every job it creates as having a complete console index
/// (<see cref="ConsoleApplyStateFilter.IndexedParameterName"/>). The parameter is written with the job itself,
/// so it costs no extra round trip. <see cref="ConsoleApplyStateFilter"/> uses it to tell a job whose consoles are
/// all in the index from one created before the index existed.
/// </summary>
internal class ConsoleClientFilter : IClientFilter
{
    public void OnCreating(CreatingContext filterContext)
    {
        filterContext.SetJobParameter(ConsoleApplyStateFilter.IndexedParameterName, true);
    }

    public void OnCreated(CreatedContext filterContext)
    {
    }
}
