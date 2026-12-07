using System;
using System.Linq;
using CatalogAPI.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Fixtures
{
    // WebApplicationFactory<Program> démarre l'API complète en mémoire
    // (serveur de test) sans ouvrir de vrai port réseau.
    public class CustomWebApplicationFactory : WebApplicationFactory<Program>
    {
        // Base DÉDIÉE aux tests : on ne touche jamais à CatalogDB
        // (celle de vos tests manuels dans Swagger).
        public static readonly string TestConnectionString =
      Environment.GetEnvironmentVariable("TEST_CONNECTION_STRING")
      ?? "Server=(localdb)\\mssqllocaldb;Database=CatalogDB_Test;Trusted_Connection=True;MultipleActiveResultSets=true";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureServices(services =>
            {
                // 1. On retire l'enregistrement d'origine du DbContext
                //    (celui qui pointe vers CatalogDB).
                var descriptor = services.SingleOrDefault(
                    d => d.ServiceType == typeof(DbContextOptions<CatalogDbContext>));
                if (descriptor != null)
                {
                    services.Remove(descriptor);
                }

                // 2. On le réenregistre vers la base de test.
                services.AddDbContext<CatalogDbContext>(options =>
                {
                    options.UseSqlServer(TestConnectionString);
                });

                // 3. On crée la base si besoin et on applique les migrations.
                var sp = services.BuildServiceProvider();
                using var scope = sp.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
                db.Database.Migrate();
            });
        }
    }
}