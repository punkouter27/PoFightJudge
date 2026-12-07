using Azure.Data.Tables;
using Azure.Identity;
using Azure.Storage.Blobs;
using PoFightJudge.Api.Common;

namespace PoFightJudge.Integration.Support;

/// <summary>
/// Connects storage integration tests to real Azure Table and Blob Storage using <see cref="DefaultAzureCredential"/>.
/// Local storage emulators are explicitly refused. Tests skip loudly unless both
/// <c>POFIGHTJUDGE_TEST_TABLE_ENDPOINT</c> and <c>POFIGHTJUDGE_TEST_BLOB_ENDPOINT</c> are set to real Azure Storage URIs.
/// </summary>
public sealed class AzureStorageFixture : IAsyncLifetime
{
    public const string TableEndpointEnvVar = "POFIGHTJUDGE_TEST_TABLE_ENDPOINT";
    public const string BlobEndpointEnvVar = "POFIGHTJUDGE_TEST_BLOB_ENDPOINT";

    public bool IsAvailable { get; private set; }

    public string Unavailable { get; private set; } =
        $"Real Azure Storage test endpoints not configured — set {TableEndpointEnvVar} and {BlobEndpointEnvVar} to run storage integration tests.";

    public TableServiceClient Tables { get; private set; } = null!;

    public BlobServiceClient Blobs { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var tableValue = Environment.GetEnvironmentVariable(TableEndpointEnvVar);
        var blobValue = Environment.GetEnvironmentVariable(BlobEndpointEnvVar);
        if (string.IsNullOrWhiteSpace(tableValue) || string.IsNullOrWhiteSpace(blobValue))
        {
            return;
        }

        StorageServiceExtensions.EnsureNotEmulatorEndpoint(tableValue, TableEndpointEnvVar);
        StorageServiceExtensions.EnsureNotEmulatorEndpoint(blobValue, BlobEndpointEnvVar);

        try
        {
            var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ExcludeEnvironmentCredential = true,
                ExcludeWorkloadIdentityCredential = true,
                ExcludeManagedIdentityCredential = true,
                ExcludeInteractiveBrowserCredential = true,
            });
            Tables = new TableServiceClient(new Uri(tableValue, UriKind.Absolute), credential);
            Blobs = new BlobServiceClient(new Uri(blobValue, UriKind.Absolute), credential);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await foreach (var _ in Tables.QueryAsync(maxPerPage: 1, cancellationToken: cts.Token).AsPages())
            {
                break;
            }

            await foreach (var _ in Blobs.GetBlobContainersAsync(cancellationToken: cts.Token).AsPages(pageSizeHint: 1))
            {
                break;
            }

            IsAvailable = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Unavailable = $"Real Azure Storage unavailable — storage integration tests skip: {ex.Message}";
            Console.WriteLine($"[AzureStorageFixture] {Unavailable}");
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;
}

[CollectionDefinition(Name)]
public sealed class AzureStorageCollection : ICollectionFixture<AzureStorageFixture>
{
    public const string Name = "AzureStorage";
}
