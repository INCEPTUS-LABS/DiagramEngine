using System.Security.Cryptography;
using Inceptus.DiagramEngine.Demo.Demo;

namespace Inceptus.DiagramEngine.UnitTests.Blazor;

public sealed class NativeDemoArtifactTests
{
    [Fact]
    public async Task DiagonalSampleRetainsReviewedNativeBytesAndRoutingIdentity()
    {
        const string resource = "Inceptus.DiagramEngine.Demo.Demo.diagonal-message.inceptus.json";
        await using var stream = typeof(BpmnDemoStartupDocumentProvider).Assembly.GetManifestResourceStream(resource)!;
        Assert.NotNull(stream);
        using var bytes = new MemoryStream();
        await stream.CopyToAsync(bytes);
        Assert.Equal("C8AB8C02E4F6E5ACF180F180956616BC24807E05BDFC6A6A6D1E555386F3BF31",
            Convert.ToHexString(SHA256.HashData(bytes.ToArray())));
        var source = (await BpmnDemoStartupDocumentProvider.ReadDocumentAsync(resource, CancellationToken.None)).CaptureSnapshot();
        Assert.Equal("a22:message-flow-acceptance", source.DocumentId.Value);
        Assert.Equal(41UL, source.Revision.Value);
        Assert.All(source.VisualModel.VisualStates, item => Assert.Empty(item.Route));
    }
}
