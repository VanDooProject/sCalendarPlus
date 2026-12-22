using SCalendarPlus.Application.Jobs;

namespace SCalendarPlus.IntegrationTests.Jobs;

internal sealed class DelegateJobHandler(string type, Func<JobContext, CancellationToken, Task> handle) : IJobHandler
{
    public string Type => type;

    public Task HandleAsync(JobContext context, CancellationToken cancellationToken) => handle(context, cancellationToken);
}
