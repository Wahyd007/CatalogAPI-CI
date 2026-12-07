using System.Data.Common;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using IntegrationTests.Fixtures;          // CORRIGÉ : l'énoncé écrit CatalogAPI.IntegrationTests.Fixtures
using CatalogAPI.Models;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Respawn;
using Xunit;

namespace IntegrationTests
{
    // IClassFixture : la factory (donc le serveur de test) est créée UNE SEULE FOIS
    //                 et partagée par tous les tests de la classe.
    // IAsyncLifetime : xUnit appelle InitializeAsync() avant CHAQUE test
    //                  et DisposeAsync() après chaque test.
    public class CatalogIntegrationTests :
        IClassFixture<CustomWebApplicationFactory>, IAsyncLifetime
    {
        private readonly HttpClient _client;
        private readonly CustomWebApplicationFactory _factory;
        private DbConnection _dbConnection = default!;
        private Respawner _respawner = default!;

        public CatalogIntegrationTests(CustomWebApplicationFactory factory)
        {
            _factory = factory;
            // Client HTTP branché sur le serveur en mémoire (pas de vrai port réseau).
            _client = factory.CreateClient();
        }

        // AVANT chaque test : on vide les tables de CatalogDB_Test.
        public async Task InitializeAsync()
        {
            _dbConnection = new SqlConnection(CustomWebApplicationFactory.TestConnectionString);
            await _dbConnection.OpenAsync();

            _respawner = await Respawner.CreateAsync(_dbConnection, new RespawnerOptions
            {
                // On garde l'historique des migrations, sinon EF croirait
                // que la base n'a jamais été migrée.
                TablesToIgnore = new Respawn.Graph.Table[] { "__EFMigrationsHistory" },
                DbAdapter = DbAdapter.SqlServer
            });

            // Supprime les lignes de toutes les tables, en gardant le schéma.
            await _respawner.ResetAsync(_dbConnection);
        }

        // APRÈS chaque test : on libère la connexion SQL.
        public async Task DisposeAsync()
        {
            await _dbConnection.CloseAsync();
            await _dbConnection.DisposeAsync();
        }

        // ---------- TEST A : POST + persistance réelle ----------
        [Fact]
        public async Task CreateProduct_ValidPayload_InsertsInSqlServerAndReturnsCreated()
        {
            // Arrange : le produit à envoyer (sans Id, c'est SQL Server qui le génère)
            var newProduct = new Product { Name = "Clavier Mecanique", Price = 129.500m };

            // Act : vraie requête HTTP POST vers l'API en mémoire
            var response = await _client.PostAsJsonAsync("/api/CatalogDb/create", newProduct);

            // Assert 1 : code 201 + en-tête Location renseigné
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.NotNull(response.Headers.Location);

            var createdProduct = await response.Content.ReadFromJsonAsync<Product>();
            Assert.NotNull(createdProduct);
            Assert.True(createdProduct.Id > 0, "L'Id doit être généré par SQL Server (IDENTITY).");
            Assert.Equal("Clavier Mecanique", createdProduct.Name);

            // Assert 2 : on relit le produit par GET pour prouver qu'il est bien en base
            var getResponse = await _client.GetAsync($"/api/CatalogDb/get-by-id/{createdProduct.Id}");
            Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);

            var fetchedProduct = await getResponse.Content.ReadFromJsonAsync<Product>();
            Assert.NotNull(fetchedProduct);
            Assert.Equal(129.500m, fetchedProduct.Price);
        }

        // ---------- TEST B : cycle de vie complet (CRUD) ----------
        [Fact]
        public async Task Product_Lifecycle_CrudFlow_Succeeds()
        {
            // 1. CREATE
            var product = new Product { Name = "Souris Pro", Price = 75.000m };
            var postResponse = await _client.PostAsJsonAsync("/api/CatalogDb/create", product);
            var created = await postResponse.Content.ReadFromJsonAsync<Product>();
            Assert.NotNull(created);

            // 2. UPDATE : on modifie le produit retourné et on l'envoie en PUT
            created.Name = "Souris Pro V2";
            created.Price = 85.000m;
            var putResponse = await _client.PutAsJsonAsync($"/api/CatalogDb/edit/{created.Id}", created);
            Assert.Equal(HttpStatusCode.NoContent, putResponse.StatusCode);

            // 3. READ : on vérifie que la modification est bien persistée
            var getResponse = await _client.GetAsync($"/api/CatalogDb/get-by-id/{created.Id}");
            var updated = await getResponse.Content.ReadFromJsonAsync<Product>();
            Assert.NotNull(updated);
            Assert.Equal("Souris Pro V2", updated.Name);
            Assert.Equal(85.000m, updated.Price);

            // 4. DELETE
            var deleteResponse = await _client.DeleteAsync($"/api/CatalogDb/delete/{created.Id}");
            Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

            // 5. VERIFY : le produit n'existe plus -> 404
            var verifyResponse = await _client.GetAsync($"/api/CatalogDb/get-by-id/{created.Id}");
            Assert.Equal(HttpStatusCode.NotFound, verifyResponse.StatusCode);
        }

        // ---------- TEST C : contrainte HasMaxLength(30) ----------
        [Fact]
        public async Task CreateProduct_NameExceedingMaxLength_TriggersValidationError()
        {
            // Arrange : nom de plus de 30 caractères (en réalité 53 ici)
            var invalidProduct = new Product
            {
                Name = "Ce nom de produit depasse largement trente caracteres",
                Price = 50.000m
            };

            // Act
            var response = await _client.PostAsJsonAsync("/api/CatalogDb/create", invalidProduct);

            // Assert : SQL Server refuse la valeur trop longue (erreur 400 ou 500 selon l'API)
            Assert.False(response.IsSuccessStatusCode,
                "SQL Server ou le modèle aurait dû rejeter un nom de plus de 30 caractères.");
        }

        // ---------- TEST D : filtre par prix (traduction LINQ -> SQL) ----------
        [Fact]
        public async Task FilterByPrice_ValidPriceAndOp_TranslatesToSqlAndReturnsCorrectCount()
        {
            // Arrange : 3 produits (400, 700, 1200)
            await _client.PostAsJsonAsync("/api/CatalogDb/create", new Product { Name = "Ecran 24", Price = 400m });
            await _client.PostAsJsonAsync("/api/CatalogDb/create", new Product { Name = "Ecran 27", Price = 700m });
            await _client.PostAsJsonAsync("/api/CatalogDb/create", new Product { Name = "Ecran 32", Price = 1200m });

            // Act : prix >= 600
            var response = await _client.GetAsync("/api/CatalogDb/filter-by-price?price=600&op=sup");

            // Assert : 700 et 1200 => 2 produits
            response.EnsureSuccessStatusCode();
            var products = await response.Content.ReadFromJsonAsync<System.Collections.Generic.List<Product>>();
            Assert.NotNull(products);
            Assert.Equal(2, products.Count);
        }

        // TEsts Ajouté pour test erreur HTTTP

        [Fact]
        public async Task EditProduct_IdMismatch_ReturnsBadRequest()
        {
            // Arrange : créer un produit réel
            var product = new Product { Name = "Casque Audio", Price = 99.000m };
            var postResponse = await _client.PostAsJsonAsync("/api/CatalogDb/create", product);
            var created = await postResponse.Content.ReadFromJsonAsync<Product>();
            Assert.NotNull(created);

            // Act : id de l'URL différent de l'id du corps JSON
            var wrongId = created.Id + 1;
            var response = await _client.PutAsJsonAsync($"/api/CatalogDb/edit/{wrongId}", created);

            // Assert
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }
}