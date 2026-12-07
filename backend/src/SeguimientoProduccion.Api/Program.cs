using SeguimientoProduccion.Api.Extensions;

var builder = WebApplication.CreateBuilder(args);
builder.ConfigureProductionApi();

var app = builder.Build();
app.UseProductionApi();
await app.InitializeProductionDataAsync();
app.Run();

public partial class Program { }
