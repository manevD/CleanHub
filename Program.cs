using AutoMapper;
using CleanHub.Config;
using CleanHub.Extensions;
using CleanHub.Infrastructure.Data;
using CleanHub.Infrastructure.Repositories;
using CleanHub.Infrastructure.Repositories.Interfaces;
using CleanHub.Services.Ai;
using CleanHub.Services.OnlinePayments;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using System.Configuration;
using System.Globalization;
using System.IO.Compression;

namespace CleanHub
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            // ----------------------------------------------------
            // Configuration
            // ----------------------------------------------------
            // builder.Configuration = appsettings.json + appsettings.{Environment}.json
            // + user-secrets (Development) + променливи на околина
            builder.Configuration.AddConfiguration<CompanyConfig>(builder.Services, "Company");
            builder.Configuration.AddConfiguration<SMTPConfig>(builder.Services, "SMTP");

            var connectionString =
                builder.Configuration.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

            var connectionStringMarti =
                builder.Configuration.GetConnectionString("DefaultConnectionMarti")
                ?? throw new InvalidOperationException("Connection string 'DefaultConnectionMarti' not found.");

            // ----------------------------------------------------
            // DbContexts
            // ----------------------------------------------------
            builder.Services.AddDbContext<ApplicationDbContext>(options =>
              options.UseSqlServer(
                    connectionString,
                    sql =>
                    {
                        sql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
                        sql.CommandTimeout(120);
                    }
                ));


            builder.Services.AddDbContext<ApplicationDbMartiContext>(options =>
                options.UseMySql(
                    connectionStringMarti,
                    new MySqlServerVersion(new Version(8, 0, 32)),
                    mysql =>
                    {
                        mysql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
                        mysql.EnableRetryOnFailure(
                            maxRetryCount: 3,
                            maxRetryDelay: TimeSpan.FromSeconds(5),
                            errorNumbersToAdd: null
                        );
                    }
                ));

            builder.Services.AddDatabaseDeveloperPageExceptionFilter();

            // ----------------------------------------------------
            // Services
            // ----------------------------------------------------
            builder.Services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
            builder.Services.AddMemoryCache();

            builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
            builder.Services.AddScoped<ICustomerRepository, CustomersRepository>();
            builder.Services.AddScoped<IDocumentsRepository, DocumentRepository>();
            builder.Services.AddScoped<IBuildingProductRepository, BuildingProductRepository>();
            builder.Services.AddScoped<IBuildingRepository, BuildingRepository>();
            builder.Services.AddScoped<IProductRepository, ProductRepository>();
            builder.Services.AddScoped<IBookFinancialsRepository, BookFinancialRepository>();
            builder.Services.AddScoped<IBookRepository, BookRepository>();
            builder.Services.AddScoped<ISpecialInvoiceRepository, SpecialInvoiceRepository>();

            // ----------------------------------------------------
            // AI (клучот: user-secrets / env AI__ApiKey — никогаш во appsettings.json)
            // ----------------------------------------------------
            builder.Services.AddOptions<AiConfig>().Bind(builder.Configuration.GetSection("AI"));
            builder.Services.AddHttpClient<ClaudeClient>();
            builder.Services.AddOptions<TelnyxConfig>().Bind(builder.Configuration.GetSection("Telnyx"));
            builder.Services.AddHttpClient<SmsSender>();
            builder.Services.AddScoped<FinanceDataService>();
            builder.Services.AddScoped<EmailSender>();
            builder.Services.AddScoped<DebtReminderService>();
            builder.Services.AddScoped<AnomalyService>();
            builder.Services.AddScoped<AssistantService>();
            builder.Services.AddScoped<AnnualReportService>();
            builder.Services.AddSingleton<AnnualReportStore>();
            builder.Services.AddHostedService<WeeklyReportHostedService>();

            // Онлајн уплати (cPay) — е-пошта: user-secrets OnlinePayments:Username / Password
            builder.Services.AddOptions<OnlinePaymentsConfig>().Bind(builder.Configuration.GetSection("OnlinePayments"));
            builder.Services.AddSingleton<OnlinePaymentStore>();
            builder.Services.AddSingleton<CpayMailImporter>();
            builder.Services.AddHostedService<OnlinePaymentsHostedService>();

            // Е-пошта со фактури во позадина (редица на диск, преживува рестарт)
            builder.Services.AddSingleton<CleanHub.Services.Email.InvoiceMailQueue>();
            builder.Services.AddHostedService<CleanHub.Services.Email.InvoiceMailHostedService>();

            // ----------------------------------------------------
            // Session
            // ----------------------------------------------------
            builder.Services.AddSession(options =>
            {
                options.IdleTimeout = TimeSpan.FromMinutes(30);
                options.Cookie.HttpOnly = true;
                options.Cookie.IsEssential = true;
            });

            // ----------------------------------------------------
            // Identity
            // ----------------------------------------------------
            builder.Services.AddIdentity<IdentityUser, IdentityRole>()
                .AddEntityFrameworkStores<ApplicationDbContext>()
                .AddDefaultTokenProviders();

            builder.Services.ConfigureApplicationCookie(options =>
            {
                options.LoginPath = "/Identity/Account/Login";
                options.AccessDeniedPath = "/Identity/Account/AccessDenied";
                options.ReturnUrlParameter = "returnUrl";

                // Одјава само по 30 минути НЕАКТИВНОСТ – секој клик го продолжува рокот (sliding).
                options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
                options.SlidingExpiration = true;
                options.Cookie.HttpOnly = true;
                options.Cookie.IsEssential = true;

                options.Events.OnRedirectToReturnUrl = context =>
                {
                    context.Response.Redirect(
                        string.IsNullOrEmpty(context.Request.Query["returnUrl"])
                            ? "/Buildings/Index"
                            : context.RedirectUri
                    );
                    return Task.CompletedTask;
                };
            });

            // ----------------------------------------------------
            // MVC / Razor / AutoMapper
            // ----------------------------------------------------
            builder.Services.AddControllersWithViews(options =>
            {
                // Броеви: прифаќа и "35,4" и "35.4"
                options.ModelBinderProviders.Insert(0, new CleanHub.Helpers.DecimalSeparatorModelBinderProvider());
            });
            builder.Services.AddRazorPages();
            // Клучевите за login-cookie се чуваат на диск (не само во меморија).
            // Без ова, секој рестарт на app pool-от (на хостингот се случува после
            // тешки функции: PDF, печатење, праќање) ги бришеше клучевите
            // и сите корисници беа исфрлани од програмата.
            var keysFolder = new DirectoryInfo(
                Path.Combine(builder.Environment.ContentRootPath, "App_Data", "DataProtection-Keys"));
            keysFolder.Create();

            builder.Services.AddDataProtection()
                .PersistKeysToFileSystem(keysFolder)
                .SetApplicationName("CleanHub");

            var mapperConfig = new MapperConfiguration(cfg =>
            {
                cfg.AddProfile(new App());
                cfg.AddProfile<App>();
                cfg.AddMaps(typeof(Profile));
            });
            builder.Services.AddSingleton(mapperConfig.CreateMapper());

            // ----------------------------------------------------
            // Compression
            // ----------------------------------------------------
            builder.Services.AddResponseCompression(options =>
            {
                options.EnableForHttps = true;
                options.Providers.Add<BrotliCompressionProvider>();
                options.Providers.Add<GzipCompressionProvider>();
                options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[] { "image/svg+xml" });
            });
            builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
            builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

            // ----------------------------------------------------
            // Build app
            // ----------------------------------------------------
            var app = builder.Build();

            // ----------------------------------------------------
            // Culture
            // ----------------------------------------------------
            var culture = new CultureInfo("mk-MK");
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;

            app.UseRequestLocalization(new RequestLocalizationOptions
            {
                DefaultRequestCulture = new RequestCulture("mk-MK"),
                SupportedCultures = new[] { culture },
                SupportedUICultures = new[] { culture }
            });

            // ----------------------------------------------------
            // Pipeline
            // ----------------------------------------------------
            if (app.Environment.IsDevelopment())
            {
                app.UseMigrationsEndPoint();
            }
            else
            {
                app.UseExceptionHandler("/Home/Error");
                app.UseHsts();
            }

            app.UseHttpsRedirection();

            // Компресија (Brotli/Gzip) за HTML, CSS, JS и JSON — мора пред статичните фајлови
            app.UseResponseCompression();

            app.UseStaticFiles(new StaticFileOptions
            {
                OnPrepareResponse = ctx =>
                {
                    ctx.Context.Response.Headers.Append("Cache-Control", "public,max-age=31536000");
                }
            });

            app.UseRouting();

            // 🔥 WICHTIGE REIHENFOLGE
            app.UseAuthentication();
            app.UseAuthorization();

            app.UseSession();

            // ----------------------------------------------------
            // Routes
            // ----------------------------------------------------
            app.MapControllerRoute(
                name: "default",
                // „/“ = јавна почетна страна (PublicController); апликацијата е на /Buildings
                pattern: "{controller=Public}/{action=Index}");

            app.MapControllerRoute(
                name: "area",
                pattern: "{area:Identity}/{controller=Account}/{action=Login}/{id?}");

            app.MapRazorPages();
            app.Use(async (context, next) =>
            {
                // cdn.jsdelivr.net: Tom Select (searchable паѓачки листи)
                context.Response.Headers["Content-Security-Policy"] =
                    "script-src 'self' 'unsafe-eval' 'unsafe-inline' https://cdn.jsdelivr.net;";
                await next();
            });
            // ----------------------------------------------------
            // Startup-Tasks (KORREKT)
            // ----------------------------------------------------
            using (var scope = app.Services.CreateScope())
            {
                var services = scope.ServiceProvider;
                CreateStaticData.CreateUsers(services).Wait();
            }

            app.Run();
        }
    }
}
