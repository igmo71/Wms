using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MudBlazor.Services;
using Serilog;
using Wms.Application.Authorization;
using Wms.Application.OpeningImports;
using Wms.Application.Reports;
using Wms.Application.WarehouseQueues;
using Wms.Data;
using Wms.Integration;
using Wms.Integration.OneS;
using Wms.WebApp.Components;
using Wms.WebApp.Components.Account;
using Wms.WebApp.Components.Pages.WarehouseQueuePages;
using Wms.WebApp.Components.Pages.InventoryCountPages;
using Wms.WebApp.Reporting;

namespace Wms.WebApp;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Host.UseSerilog((context, services, configuration) => configuration
            .ReadFrom.Configuration(context.Configuration)
            .ReadFrom.Services(services));

        // Add MudBlazor services
        builder.Services.AddMudServices();

        // Add services to the container.
        builder.Services.AddRazorComponents()
            .AddInteractiveServerComponents();

        builder.Services.AddCascadingAuthenticationState();
        builder.Services.AddScoped<IdentityRedirectManager>();
        builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

        builder.Services.AddAuthentication(options =>
            {
                options.DefaultScheme = IdentityConstants.ApplicationScheme;
                options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
            })
            .AddIdentityCookies();

        builder.Services.AddIdentityCore<ApplicationUser>(options =>
        {
            options.SignIn.RequireConfirmedAccount = true;
            options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
        })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddErrorDescriber<RussianIdentityErrorDescriber>()
            .AddSignInManager()
            .AddDefaultTokenProviders();
        builder.Services.Replace(ServiceDescriptor.Scoped<IPasswordValidator<ApplicationUser>, ApplicationPasswordValidator>());

        builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();
        builder.Services.AddScoped<ApplicationUserManagementService>();
        builder.Services.Configure<IdentityBootstrapOptions>(
            builder.Configuration.GetSection(IdentityBootstrapOptions.SectionName));

        // The shared EF context lives in Wms.Infrastructure; new use cases use this registration.
        builder.Services.AddApplicationDbContext(builder.Configuration);
        builder.Services.AddScoped<CurrentUserWarehouse>();
        var queueWarehouseModes = builder.Configuration.GetSection("WarehouseQueues:Warehouses")
            .Get<Dictionary<string, WarehouseQueueMode>>() ?? [];
        builder.Services.AddSingleton<IReadOnlyDictionary<Guid, WarehouseQueueMode>>(
            queueWarehouseModes.ToDictionary(entry => Guid.Parse(entry.Key), entry => entry.Value));
        builder.Services.AddScoped<WarehouseQueueWorkspace>();
        builder.Services.AddScoped<GetWarehouseQueueOrders>();
        builder.Services.AddScoped<FindWarehouseQueueOrderByRefKey>();
        builder.Services.AddScoped<StartWarehouseQueueOrder>();
        builder.Services.AddScoped<CompleteWarehouseQueueOrder>();
        builder.Services.AddScoped<ValidateWarehouseQueueCompletion>();
        builder.Services.AddScoped<WarehouseQueueOrderExchange>();
        builder.Services.AddScoped<IWarehouseQueueOrderSource, WarehouseQueueOrderSource>();
        builder.Services.AddOneCCatalogImports(builder.Configuration);
        builder.Services.AddReceivingSourceReader(builder.Configuration);
        builder.Services.AddShippingSourceReader(builder.Configuration);
        builder.Services.AddOneCStockBalanceReader(builder.Configuration);
        builder.Services.AddScoped<IStockReconciliationStore, StockReconciliationStore>();
        builder.Services.AddScoped<GetStockReconciliation>();
        builder.Services.AddScoped<GetEmployeeMotivationReport>();
        builder.Services.AddOpeningExportReader();
        builder.Services.AddScoped<PreviewOpeningTopology>();
        builder.Services.AddScoped<ConfirmOpeningTopology>();
        builder.Services.AddScoped<PreviewOpeningStock>();
        builder.Services.AddScoped<PostOpeningStock>();
        builder.Services.AddScoped<ConfirmOpeningStock>();

        var app = builder.Build();
        app.Logger.LogInformation(
            "Настройки 1С при запуске. Среда {EnvironmentName}, BaseAddress {BaseAddress}",
            app.Environment.EnvironmentName,
            app.Configuration["OneCClient:BaseAddress"] ?? "(не задан)");

        // Configure the HTTP request pipeline.
        if (app.Environment.IsDevelopment())
        {
            app.UseMigrationsEndPoint();
        }
        else
        {
            app.UseExceptionHandler("/Error");
            // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
            app.UseHsts();
        }
        app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

        app.UseHttpsRedirection();

        app.UseAuthentication();
        app.UseAuthorization();

        app.UseAntiforgery();

        app.MapStaticAssets();
        app.MapGet("/lpn-labels/print/{id:guid}", async (Guid id, bool? batch, bool? roll,
            LicensePlateNumberQueries labels, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var items = await labels.GetForPrintAsync(id, batch == true, ct);
            return items.Count == 0 ? Results.NotFound("Этикетки не найдены.")
                : Results.Content(Printing.LicensePlateNumberPrintDocument.Render(items, roll == true),
                    "text/html; charset=utf-8");
        }).RequireAuthorization(policy => policy.RequireRole(ApplicationRoles.Operator, ApplicationRoles.Administrator));
        app.MapGet("/storage-locations/print/{id:guid}", async Task<IResult> (Guid id, bool? batch,
            StorageLocationQueryService locations,
            HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var result = await locations.GetForPrintAsync(id, batch == true, ct);
            if (!result.IsSuccess)
                return result.Error!.Type == Wms.Common.OperationErrorType.NotFound
                    ? Results.NotFound(result.Error.Message)
                    : Results.BadRequest(result.Error.Message);
            return Results.Content(Printing.StorageLocationPrintDocument.Render(result.Value!),
                "text/html; charset=utf-8");
        }).RequireAuthorization(policy => policy.RequireRole(ApplicationRoles.Manager));
        app.MapGet("/inventory-counts/print-missed", async Task<IResult> (
            GetInventoryCountReport report, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var query = context.Request.Query;
            if (!query.ContainsKey("from") || !query.ContainsKey("to") || !query.ContainsKey("warehouse"))
                return Results.BadRequest("Укажите склад и период контроля пересчёта.");

            var state = InventoryCountReportNavigation.Parse(new Uri(context.Request.GetEncodedUrl()), report.Today, null);
            if (!state.IsSuccess)
                return Results.BadRequest(state.Error!.Message);

            var filter = new InventoryCountCoverageFilter(state.Value!.History.Scope, InventoryCountCoverageMode.Missed);
            var result = await report.ReadCoverageAsync(context.User.FindFirstValue(ClaimTypes.NameIdentifier), filter, ct);
            if (!result.IsSuccess)
                return result.Error!.Type == Wms.Common.OperationErrorType.NotFound
                    ? Results.NotFound(result.Error.Message)
                    : Results.BadRequest(result.Error.Message);

            return Results.Content(Printing.InventoryCountMissedCellsPrintDocument.Render(result.Value!, report.ToLocalTime),
                "text/html; charset=utf-8");
        }).RequireAuthorization(policy => policy.RequireRole(ApplicationRoles.Operator, ApplicationRoles.Manager));
        app.MapGet("/inventory-counts/export", async Task<IResult> (
            GetInventoryCountReport report, TimeProvider timeProvider, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var query = context.Request.Query;
            if (!query.ContainsKey("view") || !query.ContainsKey("from") || !query.ContainsKey("to")
                || !query.ContainsKey("warehouse"))
                return Results.BadRequest("Укажите представление, склад и период отчёта.");

            var state = InventoryCountReportNavigation.Parse(new Uri(context.Request.GetEncodedUrl()), report.Today, null);
            if (!state.IsSuccess)
                return Results.BadRequest(state.Error!.Message);

            var result = await InventoryCountExcel.CreateAsync(report, state.Value!,
                context.User.FindFirstValue(ClaimTypes.NameIdentifier), timeProvider.GetUtcNow(), ct);
            if (!result.IsSuccess)
                return result.Error!.Type == Wms.Common.OperationErrorType.NotFound
                    ? Results.NotFound(result.Error.Message)
                    : Results.BadRequest(result.Error.Message);

            var file = result.Value!;
            return Results.File(file.Content, InventoryCountExcel.ContentType, file.FileName);
        }).RequireAuthorization(policy => policy.RequireRole(ApplicationRoles.Operator, ApplicationRoles.Manager));
        app.MapGet("/warehouse-queues/print/{kind}/{refKey:guid}", async Task<IResult> (string kind, Guid refKey,
            GetWarehouseQueueOrders orders, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (WarehouseQueueView.ParseKind(kind) is not { } orderKind)
                return Results.BadRequest("Неизвестный вид складского ордера.");

            var result = await orders.FindAsync(context.User.FindFirstValue(ClaimTypes.NameIdentifier), orderKind, refKey, ct);
            if (!result.IsSuccess)
                return result.Error!.Type == Wms.Common.OperationErrorType.NotFound
                    ? Results.NotFound(result.Error.Message)
                    : Results.BadRequest(result.Error.Message);

            return Results.Content(Printing.WarehouseQueueOrderPrintDocument.Render(result.Value!),
                "text/html; charset=utf-8");
        }).RequireAuthorization(policy => policy.RequireRole(ApplicationRoles.Operator));
        app.MapGet("/users/{userId:guid}/badge/print", async Task<IResult> (string userId, UserManager<ApplicationUser> users,
            IWarehouseAdministratorPermissionStore permissions, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var administratorId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(administratorId) || !await permissions.HasAdministratorRoleAsync(administratorId, ct))
                return Results.Forbid();

            if (!Guid.TryParse(userId, out var badgeId) || badgeId == Guid.Empty)
                return Results.NotFound("Пользователь не найден.");
            var employee = await users.FindByIdAsync(userId);
            if (employee is null)
                return Results.NotFound("Пользователь не найден.");

            return Results.Content(Printing.EmployeeBadgePrintDocument.Render(employee.GetDisplayName(), badgeId),
                "text/html; charset=utf-8");
        }).RequireAuthorization(policy => policy.RequireRole(ApplicationRoles.Administrator));
        app.MapRazorComponents<App>()
            .AddInteractiveServerRenderMode();

        // Add additional endpoints required by the Identity /Account Razor components.
        app.MapAdditionalIdentityEndpoints();

        await IdentityDataInitializer.InitializeAsync(app.Services);

        await app.RunAsync();
    }
}
