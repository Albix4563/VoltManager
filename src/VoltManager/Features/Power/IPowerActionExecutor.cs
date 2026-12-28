using VoltManager.Models;

namespace VoltManager.Features.Power;

public interface IPowerActionExecutor
{
    void Execute(ScheduledPowerActionType action);
}
