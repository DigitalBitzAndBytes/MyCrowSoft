using MyCrowSoft.Core.Canvas;
using MyCrowSoft.Core.Security;
using MyCrowSoft.Core.Sandbox;
using Xunit;

namespace MyCrowSoft.Tests;

public class CanvasTests
{
    [Fact]
    public async Task CreateArtifact_assigns_id_and_version()
    {
        var canvas = new CrowCanvas();
        var artifact = await canvas.CreateArtifactAsync(
            ArtifactType.Markdown, "Test Doc", "# Hello\nWorld");

        Assert.NotNull(artifact.Id);
        Assert.Equal(1, artifact.Version);
        Assert.Equal("Test Doc", artifact.Title);
        Assert.Equal("# Hello\nWorld", artifact.Content);
    }

    [Fact]
    public async Task UpdateArtifact_increments_version()
    {
        var canvas = new CrowCanvas();
        var a1 = await canvas.CreateArtifactAsync(ArtifactType.Code, "main.py", "print('v1')");
        var a2 = await canvas.UpdateArtifactAsync(a1.Id, "print('v2')");

        Assert.Equal(2, a2.Version);
        Assert.Equal("print('v2')", a2.Content);
        Assert.Equal(a1.Id, a2.Id);
    }

    [Fact]
    public async Task DeleteArtifact_removes_it()
    {
        var canvas = new CrowCanvas();
        var a = await canvas.CreateArtifactAsync(ArtifactType.Html, "page", "<h1>hi</h1>");
        await canvas.DeleteArtifactAsync(a.Id);

        Assert.Null(canvas.GetArtifact(a.Id));
        Assert.Empty(canvas.Artifacts);
    }

    [Fact]
    public async Task OnCanvasEvent_fires_on_create()
    {
        var canvas = new CrowCanvas();
        CanvasEvent? received = null;
        canvas.OnCanvasEvent(evt => { received = evt; return Task.CompletedTask; });

        await canvas.CreateArtifactAsync(ArtifactType.Markdown, "test", "content");

        Assert.NotNull(received);
        Assert.Equal(CanvasEventType.Created, received!.EventType);
    }

    [Fact]
    public async Task UpdateArtifact_throws_for_unknown_id()
    {
        var canvas = new CrowCanvas();
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            canvas.UpdateArtifactAsync("nonexistent", "content"));
    }
}

public class SandboxConfigTests
{
    [Theory]
    [InlineData(SandboxMode.None, true, false)]
    [InlineData(SandboxMode.None, false, false)]
    [InlineData(SandboxMode.NonMain, true, false)]
    [InlineData(SandboxMode.NonMain, false, true)]
    [InlineData(SandboxMode.All, true, true)]
    [InlineData(SandboxMode.All, false, true)]
    public void ShouldSandbox_respects_mode_and_main_flag(
        SandboxMode mode, bool isMain, bool expected)
    {
        var config = new SandboxConfig { Mode = mode };
        var sandbox = new DockerSandbox(config, NullLogger());

        Assert.Equal(expected, sandbox.ShouldSandbox("session1", isMain));
    }

    private static Microsoft.Extensions.Logging.ILogger<DockerSandbox> NullLogger() =>
        Microsoft.Extensions.Logging.Abstractions.NullLogger<DockerSandbox>.Instance;
}
