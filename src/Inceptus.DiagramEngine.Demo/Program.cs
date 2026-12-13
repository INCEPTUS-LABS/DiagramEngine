using Inceptus.DiagramEngine.Blazor.Composition;
using System.Globalization;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Demo;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.Services.AddDiagramEngine(new DiagramEngineOptions()).AddDiagramCanvas();
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });

var host = builder.Build();
var uiCulture = DemoUiCulture.Resolve(host.Services.GetRequiredService<NavigationManager>().Uri);
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = uiCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = uiCulture;
await host.RunAsync();
