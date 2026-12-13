using System.Globalization;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseN103NativeDocumentPresentationArchitectureTests
{
    [Fact]
    public void A32ExportAndItsSharedHelpersHaveNoImportProfileDependency()
    {
        var converter = ReadProductionFile("Inceptus.Bpmn.Integration", string.Empty, "BpmnStandardConverter.cs");
        var export = converter[converter.IndexOf("public static BpmnStandardConversionResult Export", StringComparison.Ordinal)..converter.IndexOf("public static BpmnStandardConversionResult Import", StringComparison.Ordinal)];
        Assert.DoesNotContain("Profile", export, StringComparison.Ordinal);
        Assert.Contains("new BpmnXmlExporter(document).Convert()", export, StringComparison.Ordinal);
        foreach (var file in new[] { "BpmnXmlExporter.cs", "BpmnXmlExporter.Geometry.cs", "BpmnXmlConversion.cs", "BpmnXmlSchema.cs" })
        {
            var source = ReadProductionFile("Inceptus.Bpmn.Integration", string.Empty, file);
            Assert.DoesNotContain("BpmnImport", source, StringComparison.Ordinal);
            Assert.DoesNotContain("CompatibilityProfile", source, StringComparison.Ordinal);
        }
        var collector = ReadProductionFile("Inceptus.Bpmn.Integration", string.Empty, "BpmnXmlConversion.cs");
        Assert.Contains("BpmnConversionDisposition.Omitted, \"BPMN_EXPORT_OMITTED\"", collector, StringComparison.Ordinal);
        foreach (var file in new[] { "BpmnXmlImporter.cs", "BpmnXmlImporter.Geometry.cs" })
            Assert.DoesNotContain("BpmnConversionDisposition.Ignored", ReadProductionFile("Inceptus.Bpmn.Integration", string.Empty, file), StringComparison.Ordinal);
    }

    [Fact]
    public void A31TransferAndConversionBoundariesDoNotInvokeModelValidation()
    {
        var transfers = ReadProductionFile("Inceptus.DiagramEngine.Demo", "Demo", "Editor.Files.cs");
        Assert.DoesNotContain("BpmnDocumentValidator", transfers, StringComparison.Ordinal);
        Assert.DoesNotContain("ModelValidationEngine", transfers, StringComparison.Ordinal);
        Assert.Contains("NativeDocumentService", transfers, StringComparison.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepositoryRoot, "src", "Inceptus.Bpmn.Integration"), "BpmnXml*.cs")
            .Append(Path.Combine(RepositoryRoot, "src", "Inceptus.Bpmn.Integration", "BpmnStandardConverter.cs")))
        {
            var source = File.ReadAllText(file);
            Assert.DoesNotContain("BpmnDocumentValidator", source, StringComparison.Ordinal);
            Assert.DoesNotContain("ModelValidationEngine", source, StringComparison.Ordinal);
            Assert.DoesNotContain("ValidationRules", source, StringComparison.Ordinal);
        }
    }









    [Fact]
    public void ExternalToolboxReservesSpaceBesideTheResponsiveCanvas()
    {
        var styles = ReadProductionFile("Inceptus.DiagramEngine.Demo", "Demo", "Editor.razor.css");
        Assert.Contains(".rail-open { grid-template-columns:224px minmax(0,1fr)", styles, StringComparison.Ordinal);
        Assert.Contains(".rail-shut { grid-template-columns:40px minmax(0,1fr)", styles, StringComparison.Ordinal);
        Assert.Contains("@media (max-width:760px)", styles, StringComparison.Ordinal);
        Assert.Contains("grid-template-columns:min(32vw,150px) minmax(0,1fr)", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void ExternalSettingsDrawerAndModalAreViewportBounded()
    {
        var styles = ReadProductionFile("Inceptus.DiagramEngine.Demo", "Demo", "Editor.razor.css");
        Assert.Contains(".drawer { position:absolute;", styles, StringComparison.Ordinal);
        Assert.Contains(".dismiss-layer,.scrim { position:fixed; inset:0", styles, StringComparison.Ordinal);
        Assert.Contains("max-height:95dvh; overflow:auto", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeEnvelopeVersionUsesTheApprovedV2Authority()
    {
        var serializer = ReadProductionFile(
            "Inceptus.DiagramEngine.Runtime",
            "Documents",
            "NativeDocumentSerializer.cs");
        var codec = ReadProductionFile(
            "Inceptus.DiagramEngine.Runtime",
            "Documents",
            "NativeDocumentJsonCodec.cs");

        Assert.Contains("public static string FormatIdentifier => \"Inceptus.Document\";",
            serializer,
            StringComparison.Ordinal);
        Assert.Contains("public static int FormatVersion => 2;", serializer,
            StringComparison.Ordinal);
        Assert.DoesNotContain("FormatVersion = 1", serializer + codec,
            StringComparison.Ordinal);
    }

    private static string ReadProductionFile(
        string project,
        string directory,
        string fileName) =>
        File.ReadAllText(Path.Combine(RepositoryRoot, "src", project, directory, fileName));

    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName,
                        "Inceptus.DiagramEngine.sln")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate the repository root.");
        }
    }
}
