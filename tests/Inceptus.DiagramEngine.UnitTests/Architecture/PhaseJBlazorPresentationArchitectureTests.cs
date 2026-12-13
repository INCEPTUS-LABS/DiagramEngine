using System.Reflection;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Runtime.Documents;
using Microsoft.AspNetCore.Components;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseJBlazorPresentationArchitectureTests
{
    private static readonly Assembly BlazorAssembly = typeof(Inceptus.DiagramEngine.Blazor.Components.DiagramCanvas).Assembly;
    private static readonly Assembly CanvasAssembly = typeof(Canvas2DScene).Assembly;
    private static readonly Assembly ContractsAssembly = typeof(DocumentSnapshot).Assembly;
    private static readonly Assembly RuntimeAssembly = typeof(Document).Assembly;



    [Fact]
    public void PresentationIntroducesNoGenericRendererBackendOrSelectionSurface()
    {
        string[] forbiddenFragments =
        [
            "IRenderer",
            "RenderingBackend",
            "RenderBackend",
            "RendererRegistry",
            "RendererSelector",
            "RendererSelection",
            "CapabilityNegotiation",
            "IProcessingPipeline",
            "PipelineRegistry",
            "PipelineSelector",
        ];
        string[] forbiddenMembers =
        [
            "RegisterRenderer",
            "ResolveRenderer",
            "SelectRenderer",
            "RegisterRenderingBackend",
            "ResolveRenderingBackend",
            "SelectRenderingBackend",
        ];

        foreach (var type in BlazorAssembly.GetTypes())
        {
            Assert.DoesNotContain(forbiddenFragments, fragment =>
                type.Name.Contains(fragment, StringComparison.Ordinal));
            var members = type.GetMembers(
                BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            Assert.DoesNotContain(members, member => forbiddenMembers.Contains(member.Name, StringComparer.Ordinal));
        }

        var renderers = BlazorAssembly.GetTypes()
            .Concat(CanvasAssembly.GetTypes())
            .Where(type => type.Name.EndsWith("Renderer", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal([typeof(Canvas2DRenderer)], renderers);
    }

    [Fact]
    public void PresentationPublicSurfaceExposesNoLiveBrowserGraphicsResources()
    {
        var leaked = BlazorAssembly.GetExportedTypes()
            .SelectMany(GetPublicSignatureTypes)
            .Where(IsLiveBrowserResource)
            .Select(type => type.FullName ?? type.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(leaked);
    }

    [Fact]
    public void BrowserAndBlazorTypesRemainAbsentFromUpstreamPublicSurfaces()
    {
        foreach (var assembly in new[] { ContractsAssembly, RuntimeAssembly, CanvasAssembly })
        {
            var leaked = assembly.GetExportedTypes()
                .SelectMany(GetPublicSignatureTypes)
                .Where(type => IsBlazorType(type) || IsDomType(type))
                .ToArray();

            Assert.Empty(leaked);
        }
    }





    private static IEnumerable<Type> GetPublicSignatureTypes(Type type)
    {
        yield return type;
        foreach (var constructor in type.GetConstructors())
        {
            foreach (var parameter in constructor.GetParameters())
            {
                foreach (var expanded in ExpandType(parameter.ParameterType))
                {
                    yield return expanded;
                }
            }
        }

        foreach (var member in type.GetMembers(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            IEnumerable<Type> memberTypes = member switch
            {
                MethodInfo method => [method.ReturnType, .. method.GetParameters()
                    .Select(static parameter => parameter.ParameterType)],
                PropertyInfo property => [property.PropertyType],
                FieldInfo field => [field.FieldType],
                EventInfo @event when @event.EventHandlerType is not null => [@event.EventHandlerType],
                _ => [],
            };
            foreach (var memberType in memberTypes)
            {
                foreach (var expanded in ExpandType(memberType))
                {
                    yield return expanded;
                }
            }
        }
    }

    private static IEnumerable<Type> ExpandType(Type type)
    {
        yield return type;
        if (type.HasElementType && type.GetElementType() is { } element)
        {
            foreach (var expanded in ExpandType(element))
            {
                yield return expanded;
            }
        }

        foreach (var argument in type.GetGenericArguments())
        {
            foreach (var expanded in ExpandType(argument))
            {
                yield return expanded;
            }
        }
    }

    private static bool IsLiveBrowserResource(Type type) =>
        type.Name is "HTMLCanvasElement" or "CanvasRenderingContext2D" or "Path2D" or
            "ImageBitmap" or "CanvasGradient" or "CanvasPattern" or "ElementReference";

    private static bool IsDomType(Type type) => IsLiveBrowserResource(type) ||
        type.Namespace?.StartsWith("Microsoft.AspNetCore.Components.Web", StringComparison.Ordinal) == true;

    private static bool IsBlazorType(Type type) =>
        type.Namespace?.StartsWith("Microsoft.AspNetCore.Components", StringComparison.Ordinal) == true;
}
