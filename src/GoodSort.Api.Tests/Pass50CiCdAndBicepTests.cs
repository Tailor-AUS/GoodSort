namespace GoodSort.Api.Tests;

/// <summary>
/// Pins Pass 50 build-context hygiene, single-pass SQL concurrency verification,
/// workflow deduplication/caching, and the validated australiaeast Bicep blueprint.
/// </summary>
public class Pass50CiCdAndBicepTests
{
    [Fact]
    public void Dockerignore_allowlists_api_sources_and_excludes_build_artifacts_with_lf_endings()
    {
        var dockerignore = File.ReadAllText(FindRepoFile(".dockerignore"));
        Assert.DoesNotContain("\r", dockerignore, StringComparison.Ordinal);

        var lines = dockerignore
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("*", lines);
        Assert.Contains("!Dockerfile", lines);
        Assert.Contains("!src", lines);
        Assert.Contains("!src/GoodSort.Api", lines);
        Assert.Contains("!src/GoodSort.Api/**", lines);
        Assert.Contains("!src/GoodSort.ServiceDefaults", lines);
        Assert.Contains("!src/GoodSort.ServiceDefaults/**", lines);
        Assert.Contains("**/bin", lines);
        Assert.Contains("**/obj", lines);
        Assert.Contains("**/publish", lines);
    }

    [Fact]
    public void Dockerfile_uses_no_restore_on_publish_and_preserves_runtime_guards()
    {
        var dockerfile = File.ReadAllText(FindRepoFile("Dockerfile"));
        Assert.DoesNotContain("\r", dockerfile, StringComparison.Ordinal);
        Assert.Contains("dotnet publish GoodSort.Api/GoodSort.Api.csproj -c Release --no-restore -o /app", dockerfile, StringComparison.Ordinal);
        Assert.Contains("ARG GIT_SHA=unknown", dockerfile, StringComparison.Ordinal);
        Assert.Contains("ARG BUILD_TIME=unknown", dockerfile, StringComparison.Ordinal);

        var userIdx = dockerfile.IndexOf("USER $APP_UID", StringComparison.Ordinal);
        var entryIdx = dockerfile.IndexOf("ENTRYPOINT", StringComparison.Ordinal);
        Assert.True(userIdx > 0 && entryIdx > userIdx, "USER $APP_UID must appear before ENTRYPOINT.");
    }

    [Fact]
    public void Trx_verifier_script_uses_lf_endings_and_stdlib_xml_parsing()
    {
        var script = File.ReadAllText(FindRepoFile(Path.Combine("scripts", "verify-sql-concurrency-trx.py")));
        Assert.DoesNotContain("\r", script, StringComparison.Ordinal);
        Assert.Contains("xml.etree.ElementTree", script, StringComparison.Ordinal);
        Assert.Contains("UnitTestResult", script, StringComparison.Ordinal);
        Assert.Contains("TestMethod", script, StringComparison.Ordinal);
        Assert.Contains("SqlConcurrencyTests", script, StringComparison.Ordinal);
        Assert.Contains("NotExecuted", script, StringComparison.Ordinal);
        Assert.Contains("return 1", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Workflows_are_cached_deduplicated_and_keep_required_safety_gates()
    {
        var ci = File.ReadAllText(FindRepoFile(Path.Combine(".github", "workflows", "ci.yml")));
        var deploy = File.ReadAllText(FindRepoFile(Path.Combine(".github", "workflows", "deploy-api.yml")));
        var swa = File.ReadAllText(FindRepoFile(Path.Combine(".github", "workflows", "azure-static-web-apps-kind-mushroom-0fe89a200.yml")));
        var whatIf = File.ReadAllText(FindRepoFile(Path.Combine(".github", "workflows", "infra-whatif.yml")));

        foreach (var (name, content) in new[]
        {
            ("ci.yml", ci),
            ("deploy-api.yml", deploy),
            ("swa.yml", swa),
            ("infra-whatif.yml", whatIf),
        })
        {
            Assert.False(content.Contains('\r'), $"{name} must use LF line endings.");
        }

        // ci.yml: concurrency, change detection, NuGet + Next.js caching, single-pass TRX check, Bicep validation.
        Assert.Contains("concurrency:", ci, StringComparison.Ordinal);
        Assert.Contains("cancel-in-progress: ${{ github.event_name == 'pull_request' }}", ci, StringComparison.Ordinal);
        Assert.Contains("changes:", ci, StringComparison.Ordinal);
        Assert.Contains("cache: true", ci, StringComparison.Ordinal);
        Assert.Contains(".next/cache", ci, StringComparison.Ordinal);
        Assert.Contains("scripts/verify-sql-concurrency-trx.py", ci, StringComparison.Ordinal);
        Assert.Contains("previous_filename", ci, StringComparison.Ordinal);
        Assert.Contains("validate-bicep:", ci, StringComparison.Ordinal);
        Assert.Contains("az bicep build --file infra/main.bicep", ci, StringComparison.Ordinal);

        // deploy-api.yml: serialized concurrency, single-pass TRX, cached build-push-action, no dead publish or cold az acr build.
        var deployCode = StripShellComments(deploy);
        Assert.Contains("cancel-in-progress: false", deployCode, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet publish src/GoodSort.Api/GoodSort.Api.csproj", deployCode, StringComparison.Ordinal);
        Assert.DoesNotContain("az acr build", deployCode, StringComparison.Ordinal);
        Assert.Contains("docker/build-push-action@v6", deployCode, StringComparison.Ordinal);
        Assert.Contains("cache-from: type=gha", deployCode, StringComparison.Ordinal);
        Assert.Contains("scripts/verify-sql-concurrency-trx.py", deployCode, StringComparison.Ordinal);
        Assert.Contains("inputs.provision_openai == true", deployCode, StringComparison.Ordinal);
        Assert.Contains("scripts/check-secretref-hygiene.sh", deployCode, StringComparison.Ordinal);
        Assert.Contains("scripts/ensure-acs-domain-linked.sh", deployCode, StringComparison.Ordinal);

        // SWA workflow: change detection, Next.js cache, and close job not cancelled by PR concurrency group.
        Assert.Contains("changes:", swa, StringComparison.Ordinal);
        Assert.Contains(".next/cache", swa, StringComparison.Ordinal);
        var closeIdx = swa.IndexOf("close_pull_request_job:", StringComparison.Ordinal);
        var concIdx = swa.IndexOf("concurrency:", StringComparison.Ordinal);
        Assert.True(concIdx > 0 && closeIdx > concIdx, "SWA concurrency must live inside build_and_deploy_job only.");
        Assert.DoesNotContain("concurrency:", swa[closeIdx..], StringComparison.Ordinal);

        // infra-whatif.yml: strictly manual and read-only.
        var whatIfCode = StripShellComments(whatIf);
        Assert.Contains("workflow_dispatch:", whatIfCode, StringComparison.Ordinal);
        Assert.DoesNotContain("pull_request:", whatIfCode, StringComparison.Ordinal);
        Assert.DoesNotContain("\n  push:", whatIfCode, StringComparison.Ordinal);
        Assert.Contains("az deployment group what-if", whatIfCode, StringComparison.Ordinal);
        Assert.DoesNotContain("deployment group create", whatIfCode, StringComparison.Ordinal);
    }

    [Fact]
    public void Bicep_blueprint_defaults_to_australiaeast_with_security_defaults_and_no_secrets()
    {
        var requiredFiles = new[]
        {
            Path.Combine("infra", "bicepconfig.json"),
            Path.Combine("infra", "main.bicep"),
            Path.Combine("infra", "README.md"),
            Path.Combine("infra", "modules", "acr.bicep"),
            Path.Combine("infra", "modules", "keyvault.bicep"),
            Path.Combine("infra", "modules", "container-apps.bicep"),
            Path.Combine("infra", "modules", "sql.bicep"),
            Path.Combine("infra", "modules", "openai.bicep"),
            Path.Combine("infra", "modules", "acs.bicep"),
            Path.Combine("infra", "modules", "static-web-app.bicep"),
            Path.Combine("infra", "modules", "alerts.bicep"),
        };

        foreach (var rel in requiredFiles)
        {
            var text = File.ReadAllText(FindRepoFile(rel));
            Assert.False(text.Contains('\r'), $"{rel} must use LF line endings.");
            Assert.DoesNotContain("knox@tailor.au", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("tailorco.au", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Part of Tailor Group", text, StringComparison.OrdinalIgnoreCase);
        }

        var main = File.ReadAllText(FindRepoFile(Path.Combine("infra", "main.bicep")));
        var acr = File.ReadAllText(FindRepoFile(Path.Combine("infra", "modules", "acr.bicep")));
        var kv = File.ReadAllText(FindRepoFile(Path.Combine("infra", "modules", "keyvault.bicep")));
        var aca = File.ReadAllText(FindRepoFile(Path.Combine("infra", "modules", "container-apps.bicep")));
        var sql = File.ReadAllText(FindRepoFile(Path.Combine("infra", "modules", "sql.bicep")));
        var acs = File.ReadAllText(FindRepoFile(Path.Combine("infra", "modules", "acs.bicep")));

        Assert.Contains("param location string = 'australiaeast'", main, StringComparison.Ordinal);
        Assert.DoesNotContain("param location string = 'eastasia'", main, StringComparison.Ordinal);
        Assert.Contains("param containerImage string\n", main, StringComparison.Ordinal);
        Assert.DoesNotContain("containerapps-helloworld", main, StringComparison.Ordinal);
        Assert.Contains("var kvSuffix = take(suffix, 6)", main, StringComparison.Ordinal);
        Assert.Contains("var keyVaultName = 'kv-${kvLabel}-${kvSuffix}'", main, StringComparison.Ordinal);
        Assert.Contains("adminUserEnabled: false", acr, StringComparison.Ordinal);
        Assert.Contains("enableRbacAuthorization: true", kv, StringComparison.Ordinal);
        Assert.Contains("enablePurgeProtection: true", kv, StringComparison.Ordinal);
        Assert.Contains("minimalTlsVersion: '1.2'", sql, StringComparison.Ordinal);
        Assert.Contains("path: '/api/health'", aca, StringComparison.Ordinal);
        Assert.Contains("dataLocation: 'Australia'", acs, StringComparison.Ordinal);
    }

    [Fact]
    public void Workflows_use_azure_oidc_without_static_credentials_and_expose_ci_gate()
    {
        var ci = File.ReadAllText(FindRepoFile(Path.Combine(".github", "workflows", "ci.yml")));
        Assert.DoesNotContain("\r", ci, StringComparison.Ordinal);
        Assert.Contains("ci-gate:", ci, StringComparison.Ordinal);
        Assert.Contains("name: CI Gate", ci, StringComparison.Ordinal);
        Assert.Contains("if: always()", ci, StringComparison.Ordinal);

        foreach (var wf in new[]
        {
            "deploy-api.yml",
            "acs-domain-guard.yml",
            "infra-whatif.yml",
            "prune-swa-previews.yml",
        })
        {
            var text = File.ReadAllText(FindRepoFile(Path.Combine(".github", "workflows", wf)));
            Assert.False(text.Contains('\r'), $"{wf} must use LF line endings.");
            Assert.Contains("id-token: write", text, StringComparison.Ordinal);
            Assert.Contains("client-id: ${{ secrets.AZURE_CLIENT_ID }}", text, StringComparison.Ordinal);
            Assert.Contains("tenant-id: ${{ secrets.AZURE_TENANT_ID }}", text, StringComparison.Ordinal);
            Assert.Contains("subscription-id: ${{ secrets.AZURE_SUBSCRIPTION_ID }}", text, StringComparison.Ordinal);
            Assert.DoesNotContain("AZURE_CREDENTIALS", text, StringComparison.Ordinal);
        }
    }

    private static string StripShellComments(string text) =>
        string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith('#')));

    private static string FindRepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relative)))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, relative);
    }
}
