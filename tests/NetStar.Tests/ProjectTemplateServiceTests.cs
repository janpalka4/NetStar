using NetStar.Core.Workspace;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class ProjectTemplateServiceTests
{
    [Fact]
    public async Task ListAllTemplatesAsync_AggregatesProvidersAndIsolatesFailures()
    {
        var service = new ProjectTemplateService();
        service.Register(new FakeProvider("failing", 200, throwOnList: true));
        service.Register(new FakeProvider("csharp", 100, templates:
        [
            new ProjectTemplateInfo
            {
                ProviderId = "csharp",
                ShortName = "sln",
                DisplayName = "Solution File",
                Type = "solution"
            },
            new ProjectTemplateInfo
            {
                ProviderId = "csharp",
                ShortName = "console",
                DisplayName = "Console App",
                Type = "project",
                Language = "C#"
            }
        ]));

        var templates = await service.ListAllTemplatesAsync();

        Assert.Equal(2, templates.Count);
        Assert.Equal("console", templates[0].ShortName);
        Assert.Equal("sln", templates[1].ShortName);
    }

    [Fact]
    public async Task CreateAsync_ReturnsError_WhenProviderMissing()
    {
        var service = new ProjectTemplateService();

        var result = await service.CreateAsync(new ProjectCreationRequest
        {
            ProviderId = "unknown",
            TemplateShortName = "console",
            Name = "App",
            OutputDirectory = "/tmp/App"
        });

        Assert.False(result.Success);
        Assert.Contains("unknown", result.ErrorMessage);
    }

    private sealed class FakeProvider(
        string id,
        int priority,
        IReadOnlyList<ProjectTemplateInfo>? templates = null,
        bool throwOnList = false) : IProjectTemplateProvider
    {
        public string Id => id;
        public string DisplayName => id;
        public int Priority => priority;

        public Task<IReadOnlyList<ProjectTemplateInfo>> ListTemplatesAsync(CancellationToken cancellationToken = default)
        {
            if (throwOnList)
            {
                throw new InvalidOperationException("Boom");
            }

            return Task.FromResult(templates ?? []);
        }

        public Task<ProjectTemplateDetails?> GetTemplateDetailsAsync(
            string shortName,
            string? language = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<ProjectTemplateDetails?>(null);

        public Task<ProjectCreationResult> CreateAsync(
            ProjectCreationRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProjectCreationResult(true, request.OutputDirectory, "ok"));
    }
}
