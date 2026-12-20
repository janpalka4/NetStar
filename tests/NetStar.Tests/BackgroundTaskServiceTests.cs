using NetStar.Core.Tasks;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class BackgroundTaskServiceTests
{
    [Fact]
    public void ReportAndComplete_UpdatesActiveTasksAndRaisesEvents()
    {
        var service = new BackgroundTaskService();
        var snapshots = new List<int>();
        service.TasksChanged += (_, list) => snapshots.Add(list.Count);

        service.Report(new BackgroundTaskInfo("t1", "Roslyn", "1/3", Completed: 1, Total: 3));
        Assert.Single(service.ActiveTasks);
        Assert.Equal("1/3", service.ActiveTasks[0].Detail);

        service.Complete("t1");
        Assert.Empty(service.ActiveTasks);
        Assert.Equal([1, 0], snapshots);
    }

    [Fact]
    public void CancelAndFail_RemovesTask()
    {
        var service = new BackgroundTaskService();
        service.Report(new BackgroundTaskInfo("a", "Task A"));
        service.Report(new BackgroundTaskInfo("b", "Task B"));

        service.Cancel("a");
        Assert.Single(service.ActiveTasks);
        Assert.Equal("b", service.ActiveTasks[0].Id);

        service.Fail("b", "boom");
        Assert.Empty(service.ActiveTasks);
    }
}
