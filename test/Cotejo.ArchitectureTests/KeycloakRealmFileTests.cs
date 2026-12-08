using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// ADR-0011 sections 2 to 6: structural checks of the Development realm file imported by the AppHost.
/// There is no Keycloak in these tests; the token contract against a real Keycloak is a separate task.
/// </summary>
public class KeycloakRealmFileTests
{
    private const string TenantA = "00000000-5eed-0000-0000-000000000001";
    private const string TenantB = "00000000-5eed-0000-0000-000000000002";
    private const string DevClient = "cotejo-dev";
    private const string BackOfficeClient = "cotejo-backoffice-dev";
    private const string ProvisionerSecretPlaceholder = "${COTEJO_PROVISIONER_SECRET}";
    private const string OnboardingClient = "cotejo-onboarding";
    private const string OnboardingSecretPlaceholder = "${COTEJO_ONBOARDING_SECRET}";

    private static readonly Lazy<JsonObject> Realm = new(() =>
        JsonNode.Parse(File.ReadAllText(RealmPath()))!.AsObject());

    public static TheoryData<string> ClientIds => new(Clients().Select(ClientId));

    public static TheoryData<string> PersonClients => new("cotejo-web", DevClient);

    public static TheoryData<string> MachineClients => new("cotejo-provisioner", OnboardingClient, BackOfficeClient);

    [Fact]
    public void Realm_is_named_cotejo_and_enabled()
    {
        Realm.Value["realm"]!.GetValue<string>().Should().Be("cotejo");
        Realm.Value["enabled"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public void Self_registration_is_off_and_admin_events_are_on()
    {
        Realm.Value["registrationAllowed"]!.GetValue<bool>().Should().BeFalse();
        Realm.Value["adminEventsEnabled"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public void Realm_declares_exactly_the_expected_clients() =>
        Clients().Select(ClientId).Should().BeEquivalentTo(
            "cotejo-api", "cotejo-web", DevClient, "cotejo-provisioner", OnboardingClient, BackOfficeClient);

    [Theory]
    [MemberData(nameof(ClientIds))]
    public void Implicit_flow_is_off_on_every_client(string clientId) =>
        Flag(Client(clientId), "implicitFlowEnabled").Should().BeFalse();

    [Theory]
    [MemberData(nameof(ClientIds))]
    public void Direct_access_grants_are_on_only_for_the_dev_client(string clientId) =>
        Flag(Client(clientId), "directAccessGrantsEnabled").Should().Be(clientId == DevClient);

    [Fact]
    public void Resource_client_cotejo_api_is_bearer_only_and_obtains_no_tokens()
    {
        var api = Client("cotejo-api");
        Flag(api, "bearerOnly").Should().BeTrue();
        Flag(api, "standardFlowEnabled").Should().BeFalse();
        Flag(api, "serviceAccountsEnabled").Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(PersonClients))]
    public void Person_clients_are_public_and_require_PKCE_S256(string clientId)
    {
        var client = Client(clientId);
        Flag(client, "publicClient").Should().BeTrue();
        Flag(client, "standardFlowEnabled").Should().BeTrue();
        client["attributes"]!["pkce.code.challenge.method"]!.GetValue<string>().Should().Be("S256");
    }

    [Theory]
    [MemberData(nameof(PersonClients))]
    public void Person_clients_get_cotejo_user_as_a_default_scope(string clientId) =>
        Strings(Client(clientId)["defaultClientScopes"]).Should().Contain("cotejo-user");

    [Theory]
    [MemberData(nameof(MachineClients))]
    public void Machine_clients_are_confidential_client_credentials_only_without_cotejo_user(string clientId)
    {
        var client = Client(clientId);
        Flag(client, "publicClient").Should().BeFalse();
        Flag(client, "serviceAccountsEnabled").Should().BeTrue();
        Flag(client, "standardFlowEnabled").Should().BeFalse();
        Strings(client["defaultClientScopes"]).Should().NotContain("cotejo-user");
    }

    [Fact]
    public void Provisioner_service_account_has_only_view_clients_and_manage_clients()
    {
        var account = Realm.Value["users"]!.AsArray()
            .Single(user => user!["serviceAccountClientId"]?.GetValue<string>() == "cotejo-provisioner")!;
        var clientRoles = account["clientRoles"]!.AsObject();

        clientRoles.Select(pair => pair.Key).Should().Equal("realm-management");
        Strings(clientRoles["realm-management"]).Should().BeEquivalentTo("view-clients", "manage-clients");
        account["realmRoles"].Should().BeNull();
    }

    [Fact]
    public void Provisioner_can_call_the_admin_api_and_create_only_the_mapper_types_of_a_machine_client()
    {
        // Keycloak 26.8 needs the kc-admin-api scope on an admin token, and refuses client administrators
        // (manage-clients without manage-realm) every protocol mapper type that is not listed here.
        Strings(Client("cotejo-provisioner")["defaultClientScopes"]).Should().Contain("kc-admin-api");
        Realm.Value["clientScopes"]!.AsArray()
            .Single(scope => scope!["name"]!.GetValue<string>() == "kc-admin-api")!["protocolMappers"]!.AsArray()
            .Select(mapper => mapper!["protocolMapper"]!.GetValue<string>())
            .Should().Equal("oidc-admin-api-audience-mapper");
        Realm.Value["attributes"]!["allowedProtocolMapperTypesForClientAdministrators"]!.GetValue<string>().Split(',')
            .Should().BeEquivalentTo("oidc-hardcoded-claim-mapper", "oidc-hardcoded-role-mapper", "oidc-audience-mapper");
    }

    [Fact]
    public void Cotejo_api_has_the_four_tenant_roles_and_platform_admin() =>
        Realm.Value["roles"]!["client"]!["cotejo-api"]!.AsArray()
            .Select(role => role!["name"]!.GetValue<string>())
            .Should().BeEquivalentTo("viewer", "analyst", "tenant-admin", "integration", "platform-admin");

    [Fact]
    public void Back_office_client_is_client_credentials_only_with_a_300_second_token()
    {
        var client = Client(BackOfficeClient);

        Flag(client, "publicClient").Should().BeFalse();
        Flag(client, "serviceAccountsEnabled").Should().BeTrue();
        Flag(client, "standardFlowEnabled").Should().BeFalse();
        Flag(client, "implicitFlowEnabled").Should().BeFalse();
        Flag(client, "directAccessGrantsEnabled").Should().BeFalse();
        client["attributes"]!["access.token.lifespan"]!.GetValue<string>().Should().Be("300");
        Strings(client["defaultClientScopes"]).Should().Equal("basic");
        Strings(client["optionalClientScopes"]).Should().BeEmpty();
    }

    [Fact]
    public void Back_office_client_has_only_hardcoded_mappers_and_no_tenant_id_mapper()
    {
        var mappers = Client(BackOfficeClient)["protocolMappers"]!.AsArray().Select(mapper => mapper!).ToList();

        mappers.Select(mapper => mapper["protocolMapper"]!.GetValue<string>()).Should().OnlyContain(type =>
            type == "oidc-hardcoded-claim-mapper" || type == "oidc-hardcoded-role-mapper" || type == "oidc-audience-mapper");
        mappers.Select(mapper => mapper["config"]!["claim.name"]?.GetValue<string>()).Should().NotContain("tenant_id");

        var principalType = mappers.Single(mapper => mapper["config"]!["claim.name"]?.GetValue<string>() == "principal_type");
        principalType["config"]!["claim.value"]!.GetValue<string>().Should().Be("platform");
        mappers.Single(mapper => mapper["protocolMapper"]!.GetValue<string>() == "oidc-hardcoded-role-mapper")["config"]!["role"]!
            .GetValue<string>().Should().Be("cotejo-api.platform-admin");
        mappers.Single(mapper => mapper["config"]!["claim.name"]?.GetValue<string>() == "roles")["config"]!["claim.value"]!
            .GetValue<string>().Should().Be("[\"platform-admin\"]");
        mappers.Single(mapper => mapper["protocolMapper"]!.GetValue<string>() == "oidc-audience-mapper")["config"]!["included.client.audience"]!
            .GetValue<string>().Should().Be("cotejo-api");
    }

    [Fact]
    public void No_user_is_mapped_to_platform_admin_and_the_role_is_not_composite()
    {
        foreach (var user in Realm.Value["users"]!.AsArray())
        {
            Strings(user!["clientRoles"]?["cotejo-api"]).Should().NotContain("platform-admin");
            Strings(user["realmRoles"]).Should().NotContain("platform-admin");
        }

        Realm.Value["roles"]!["client"]!["cotejo-api"]!.AsArray()
            .Where(role => role!["composite"]?.GetValue<bool>() == true)
            .SelectMany(role => Strings(role!["composites"]!["client"]!["cotejo-api"]))
            .Should().NotContain("platform-admin", "no tenant role may include it");
    }

    [Fact]
    public void Cotejo_user_scope_has_the_tenant_principal_roles_and_audience_mappers() =>
        Mappers().Select(mapper => mapper["protocolMapper"]!.GetValue<string>()).Should().BeEquivalentTo(
            "oidc-usermodel-attribute-mapper",
            "oidc-hardcoded-claim-mapper",
            "oidc-usermodel-client-role-mapper",
            "oidc-audience-mapper");

    [Fact]
    public void Tenant_id_mapper_is_a_single_valued_string_in_the_access_token_only()
    {
        var config = Mapper("tenant_id")["config"]!;

        config["user.attribute"]!.GetValue<string>().Should().Be("tenant_id");
        config["claim.name"]!.GetValue<string>().Should().Be("tenant_id");
        config["jsonType.label"]!.GetValue<string>().Should().Be("String");
        config["multivalued"]!.GetValue<string>().Should().Be("false");
        config["aggregate.attrs"]!.GetValue<string>().Should().Be("false");
        config["access.token.claim"]!.GetValue<string>().Should().Be("true");
        config["id.token.claim"]!.GetValue<string>().Should().Be("false");
        config["userinfo.token.claim"]!.GetValue<string>().Should().Be("false");
    }

    [Fact]
    public void Principal_type_mapper_emits_user_in_the_access_token_only()
    {
        var config = Mapper("principal_type")["config"]!;

        config["claim.name"]!.GetValue<string>().Should().Be("principal_type");
        config["claim.value"]!.GetValue<string>().Should().Be("user");
        config["access.token.claim"]!.GetValue<string>().Should().Be("true");
        config["id.token.claim"]!.GetValue<string>().Should().Be("false");
    }

    [Fact]
    public void Roles_mapper_emits_the_cotejo_api_roles_as_a_flat_multivalued_roles_claim()
    {
        var config = Mapper("roles")["config"]!;

        config["usermodel.clientRoleMapping.clientId"]!.GetValue<string>().Should().Be("cotejo-api");
        config["claim.name"]!.GetValue<string>().Should().Be("roles");
        config["multivalued"]!.GetValue<string>().Should().Be("true");
        config["access.token.claim"]!.GetValue<string>().Should().Be("true");
        config["id.token.claim"]!.GetValue<string>().Should().Be("false");
    }

    [Fact]
    public void Audience_mapper_adds_cotejo_api_to_the_access_token()
    {
        var config = Mapper("audience cotejo-api")["config"]!;

        config["included.client.audience"]!.GetValue<string>().Should().Be("cotejo-api");
        config["access.token.claim"]!.GetValue<string>().Should().Be("true");
    }

    [Fact]
    public void User_profile_declares_tenant_id_viewable_and_editable_by_admin_only()
    {
        var tenantId = UserProfile()["attributes"]!.AsArray()
            .Single(attribute => attribute!["name"]!.GetValue<string>() == "tenant_id")!;
        var permissions = tenantId["permissions"]!;

        Strings(permissions["view"]).Should().Equal("admin");
        Strings(permissions["edit"]).Should().Equal("admin");
        tenantId["multivalued"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public void User_profile_declares_the_onboarding_id_viewable_and_editable_by_admin_only()
    {
        var onboardingId = UserProfile()["attributes"]!.AsArray()
            .Single(attribute => attribute!["name"]!.GetValue<string>() == "cotejo.onboarding_id")!;
        var permissions = onboardingId["permissions"]!;

        Strings(permissions["view"]).Should().Equal("admin");
        Strings(permissions["edit"]).Should().Equal("admin");
        onboardingId["multivalued"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public void User_profile_has_no_unmanaged_attribute_policy_so_users_cannot_write_arbitrary_attributes() =>
        UserProfile()["unmanagedAttributePolicy"].Should().BeNull();

    [Theory]
    [InlineData("a", TenantA)]
    [InlineData("b", TenantB)]
    public void Each_seed_tenant_has_a_dev_user_of_every_person_role(string tenant, string tenantId)
    {
        var users = Realm.Value["users"]!.AsArray()
            .Where(user => user!["attributes"]?["tenant_id"] is not null
                && Strings(user["attributes"]!["tenant_id"]).Contains(tenantId))
            .ToList();

        users.Select(user => user!["username"]!.GetValue<string>()).Should().BeEquivalentTo(
            $"viewer-{tenant}", $"analyst-{tenant}", $"tenant-admin-{tenant}");
        foreach (var user in users)
        {
            Strings(user!["attributes"]!["tenant_id"]).Should().ContainSingle();
            Strings(user["clientRoles"]!["cotejo-api"]).Should().ContainSingle();
        }
    }

    [Fact]
    public void Seed_tenants_are_distinct_canonical_5eed_guids()
    {
        TenantA.Should().Be("00000000-5eed-0000-0000-000000000001");
        Guid.Parse(TenantB).ToString("D").Should().Be(TenantB);
        TenantB.Should().Contain("-5eed-").And.NotBe(TenantA);
    }

    [Fact]
    public void Passwords_and_secrets_are_all_marked_dev_only()
    {
        var secrets = Realm.Value["users"]!.AsArray()
            .SelectMany(user => user!["credentials"]?.AsArray() ?? [])
            .Select(credential => credential!["value"]!.GetValue<string>())
            .Concat(Clients().Select(client => client["secret"]?.GetValue<string>()).OfType<string>())
            .ToList();

        secrets.Should().NotBeEmpty();
        secrets.Should().OnlyContain(secret =>
            secret.StartsWith("DEV-ONLY-", StringComparison.Ordinal) || secret == ProvisionerSecretPlaceholder
            || secret == OnboardingSecretPlaceholder);
    }

    [Fact]
    public void Provisioner_secret_is_a_placeholder_filled_from_the_AppHost_secret_parameter()
    {
        Client("cotejo-provisioner")["secret"]!.GetValue<string>().Should().Be(ProvisionerSecretPlaceholder);

        var source = File.ReadAllText(Path.Combine(RepositoryLayout.RootDirectory, "src", "Cotejo.AppHost", "AppHost.cs"));
        source.Should().Contain("AddParameter(\"cotejo-provisioner-secret\", secret: true)")
            .And.Contain("WithEnvironment(\"COTEJO_PROVISIONER_SECRET\", provisionerSecret)")
            .And.Contain("WithEnvironment(\"Identity__ProvisionerClientSecret\", provisionerSecret)");
    }

    [Fact]
    public void Onboarding_service_account_has_only_view_users_and_manage_users()
    {
        var account = Realm.Value["users"]!.AsArray()
            .Single(user => user!["serviceAccountClientId"]?.GetValue<string>() == OnboardingClient)!;
        var clientRoles = account["clientRoles"]!.AsObject();

        clientRoles.Select(pair => pair.Key).Should().Equal("realm-management");
        Strings(clientRoles["realm-management"]).Should().BeEquivalentTo("view-users", "manage-users");
        account["realmRoles"].Should().BeNull();
    }

    [Fact]
    public void Onboarding_client_can_call_the_admin_api_and_the_provisioner_holds_no_user_management()
    {
        Strings(Client(OnboardingClient)["defaultClientScopes"]).Should().BeEquivalentTo("basic", "kc-admin-api");

        var provisioner = Realm.Value["users"]!.AsArray()
            .Single(user => user!["serviceAccountClientId"]?.GetValue<string>() == "cotejo-provisioner")!;
        Strings(provisioner["clientRoles"]!["realm-management"]).Should().NotContain("manage-users").And.NotContain("view-users");
    }

    [Fact]
    public void Onboarding_secret_is_a_placeholder_filled_from_the_AppHost_secret_parameter()
    {
        Client(OnboardingClient)["secret"]!.GetValue<string>().Should().Be(OnboardingSecretPlaceholder);

        var source = File.ReadAllText(Path.Combine(RepositoryLayout.RootDirectory, "src", "Cotejo.AppHost", "AppHost.cs"));
        source.Should().Contain("AddParameter(\"cotejo-onboarding-secret\", secret: true)")
            .And.Contain("WithEnvironment(\"COTEJO_ONBOARDING_SECRET\", onboardingSecret)");
    }

    [Fact]
    public void Duplicate_emails_are_off_and_smtp_points_at_the_mailpit_container_with_a_fixed_dev_sender()
    {
        Realm.Value["duplicateEmailsAllowed"]!.GetValue<bool>().Should().BeFalse();

        var smtp = Realm.Value["smtpServer"]!;
        smtp["host"]!.GetValue<string>().Should().Be("mailpit");
        smtp["port"]!.GetValue<string>().Should().Be("1025");
        smtp["from"]!.GetValue<string>().Should().Be("no-reply@cotejo.test");
        smtp["auth"]!.GetValue<string>().Should().Be("false");

        var source = File.ReadAllText(Path.Combine(RepositoryLayout.RootDirectory, "src", "Cotejo.AppHost", "AppHost.cs"));
        source.Should().Contain("AddContainer(\"mailpit\"");
    }

    [Fact]
    public void Mailpit_image_tag_is_pinned_and_not_latest()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryLayout.RootDirectory, "src", "Cotejo.AppHost", "AppHost.cs"));

        System.Text.RegularExpressions.Regex.IsMatch(source, "AddContainer\\(\"mailpit\", \"[^\"]*axllent/mailpit\", \"v\\d+\\.\\d+\\.\\d+\"\\)")
            .Should().BeTrue("the image must be pinned to an explicit version tag (ADR-0005)");
    }

    [Fact]
    public void Realm_file_holds_no_private_keys_or_tokens() =>
        File.ReadAllText(RealmPath()).Should()
            .NotContain("PRIVATE KEY").And.NotContain("privateKey").And.NotContain("eyJ");

    [Fact]
    public void AppHost_imports_the_realm_file_only_in_Development()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryLayout.RootDirectory, "src", "Cotejo.AppHost", "AppHost.cs"));

        source.Should().Contain("WithRealmImport(\"./Keycloak/cotejo-realm.json\")");
        source.IndexOf("IsDevelopment()", StringComparison.Ordinal).Should().BePositive()
            .And.BeLessThan(source.IndexOf("WithRealmImport", StringComparison.Ordinal));
    }

    private static string RealmPath() =>
        Path.Combine(RepositoryLayout.RootDirectory, "src", "Cotejo.AppHost", "Keycloak", "cotejo-realm.json");

    private static List<JsonNode> Clients() =>
        Realm.Value["clients"]!.AsArray().Select(client => client!).ToList();

    private static string ClientId(JsonNode client) => client["clientId"]!.GetValue<string>();

    private static JsonNode Client(string clientId) => Clients().Single(client => ClientId(client) == clientId);

    private static bool Flag(JsonNode client, string name) => client[name]!.GetValue<bool>();

    private static List<string> Strings(JsonNode? array) =>
        array?.AsArray().Select(item => item!.GetValue<string>()).ToList() ?? [];

    private static JsonNode CotejoUserScope() =>
        Realm.Value["clientScopes"]!.AsArray().Single(scope => scope!["name"]!.GetValue<string>() == "cotejo-user")!;

    private static List<JsonNode> Mappers() =>
        CotejoUserScope()["protocolMappers"]!.AsArray().Select(mapper => mapper!).ToList();

    private static JsonNode Mapper(string name) =>
        Mappers().Single(mapper => mapper["name"]!.GetValue<string>() == name);

    private static JsonNode UserProfile() =>
        JsonNode.Parse(
            Realm.Value["components"]!["org.keycloak.userprofile.UserProfileProvider"]![0]!["config"]!["kc.user.profile.config"]![0]!
                .GetValue<string>())!;
}
