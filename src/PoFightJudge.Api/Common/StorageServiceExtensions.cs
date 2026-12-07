using Azure.Core;
using Azure.Data.Tables;
using Azure.Identity;
using Azure.Storage.Blobs;
using PoFightJudge.Api.Features.Diagnostics;
using PoFightJudge.Api.Features.Storage;
using PoFightJudge.Shared.Configuration;

namespace PoFightJudge.Api.Common;

/// <summary>Container names, bound from <c>PoFightJudge:Storage</c>.</summary>
public sealed record StorageContainers(string AudioContainer, string FacesContainer, string TtsCacheContainer)
{
    public static StorageContainers From(IConfiguration configuration) => new(
        configuration[ConfigKeys.Storage.AudioContainer] ?? "pofightjudge-audio",
        configuration[ConfigKeys.Storage.FacesContainer] ?? "pofightjudge-faces",
        configuration[ConfigKeys.Storage.TtsCacheContainer] ?? "pofightjudge-ttscache");
}

public static class StorageServiceExtensions
{
    private const string LegacyUseEmulatorToggle = $"{Toggles.Section}:UseAzurite";

    private static readonly int[] EmulatorPorts = [10000, 10001, 10002, 12000, 12002];

    /// <summary>
    /// Identity-only Azure Storage: both clients bind to real Azure Storage endpoint URIs and authenticate with one shared
    /// <see cref="DefaultAzureCredential"/> — managed identity in Azure, <c>az login</c> locally. Local storage emulators
    /// and connection strings are explicitly refused (and BannedSymbols.txt makes connection-string constructors a build error).
    /// A missing endpoint must not throw here: these are eagerly constructed singletons, so a throw would kill the host
    /// during <c>Build()</c> and defeat the degraded-mode contract. An unreachable placeholder is bound instead and the
    /// storage health check reports the real problem.
    /// </summary>
    public static IServiceCollection AddPoStorage(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        if (configuration.GetValue<bool>(LegacyUseEmulatorToggle))
        {
            throw new InvalidOperationException("Local storage emulators are prohibited. Configure real Azure Storage endpoints instead.");
        }

        // Locally the cloud-only providers (environment, workload identity, IMDS) only add probing before `az login`
        // is tried — in the Test host IMDS alone retried six times and took the first Azure OpenAI call past thirty
        // seconds (2026-10-27). Production keeps the full chain, where managed identity is the one that answers.
        TokenCredential credential = !environment.IsProduction()
            ? new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ExcludeEnvironmentCredential = true,
                ExcludeWorkloadIdentityCredential = true,
                ExcludeManagedIdentityCredential = true,
                ExcludeInteractiveBrowserCredential = true,
            })
            : new DefaultAzureCredential();

        // The same identity signs the Azure OpenAI calls, so it is shared rather than built twice.
        services.AddSingleton(credential);

        var tableEndpoint = EndpointOrPlaceholder(configuration, ConfigKeys.Storage.TableEndpoint, "table");
        var blobEndpoint = EndpointOrPlaceholder(configuration, ConfigKeys.Storage.BlobEndpoint, "blob");

        services.AddSingleton(new TableServiceClient(tableEndpoint, credential));
        services.AddSingleton(new BlobServiceClient(blobEndpoint, credential));
        services.AddSingleton(StorageContainers.From(configuration));
        services.AddSingleton<IAudioBlobStore, AudioBlobStore>();
        services.AddHealthChecks().AddCheck<StorageHealthCheck>("storage", tags: [HealthEndpoints.ReadyTag]);
        return services;
    }

    /// <summary>
    /// Refuses emulator/loopback storage settings (such as <c>UseDevelopmentStorage=true</c>, <c>devstoreaccount1</c>,
    /// loopback hosts, or emulator ports). Real Azure Storage endpoints are required locally and in Azure.
    /// </summary>
    public static void EnsureNotEmulatorEndpoint(string? value, string key)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var trimmed = value.Trim();
        if (trimmed.Contains("UseDevelopmentStorage", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("devstoreaccount1", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("azurite", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Storage setting '{key}' must point to real Azure Storage; local emulators are prohibited.");
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.IsLoopback || EmulatorPorts.Contains(uri.Port)))
        {
            throw new InvalidOperationException($"Storage setting '{key}' cannot target loopback or emulator ports ({uri.Host}:{uri.Port}); real Azure Storage is required.");
        }
    }

    /// <summary>A well-formed URI keeps client construction total; misconfiguration surfaces as a degraded app, not a dead host.</summary>
    public static Uri EndpointOrPlaceholder(IConfiguration configuration, string key, string service)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var configured = configuration[key];
        EnsureNotEmulatorEndpoint(configured, key);
        return !string.IsNullOrWhiteSpace(configured) && Uri.TryCreate(configured, UriKind.Absolute, out var endpoint)
            ? endpoint
            : new Uri($"https://unconfigured.{service}.core.windows.net/");
    }
}
