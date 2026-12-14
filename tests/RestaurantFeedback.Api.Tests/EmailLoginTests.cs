using System.Net;
using System.Net.Http.Json;
using RestaurantFeedback.Api.Dtos;

namespace RestaurantFeedback.Api.Tests;

/// <summary>
/// People sign in with their email address: nobody is asked for a username. Only a shared team login has a login
/// name, and a username someone was given before keeps working.
/// </summary>
[Collection(ApiCollection.Name)]
public class EmailLoginTests(ApiFactory factory)
{
    private const string Pass = "Email!12345";

    private async Task<LoginResponse?> SignIn(string login, string password)
    {
        var res = await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest(login, password));
        return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<LoginResponse>() : null;
    }

    [Fact]
    public async Task A_person_is_added_with_only_an_email_address_and_signs_in_with_it()
    {
        var site = await factory.LoginAsync(ApiFactory.SuperAdminUser, ApiFactory.SuperAdminPassword);

        // ---- A new group: its administrator and owner are given no username at all.
        GroupRequest Group(string? adminEmail, string ownerEmail) => new()
        {
            Name = "Email Login Group",
            Admins = [new UserRequest { DisplayName = "Erin Email", Email = adminEmail, Password = Pass, Role = "GroupAdmin" }],
            Owners = [new UserRequest { DisplayName = "Otto Owner", Email = ownerEmail, Password = Pass, Role = "Owner" }],
            Restaurants =
            [
                new RestaurantRequest { Name = "Email Diner", StreetAddress = "1 Email St", City = "Joliet", State = "IL", Zip = "60431", Phone = "815-555-0003", OwnerUsernames = ["Otto.Owner@Example.com"] },
                new RestaurantRequest { Name = "Email Cafe", StreetAddress = "2 Email St", City = "Joliet", State = "IL", Zip = "60431", Phone = "815-555-0004", OwnerUsernames = [] }
            ]
        };
        // Without an address there is nothing to sign in with, and two people cannot share one.
        var none = await site.PostAsJsonAsync("/api/groups", Group(null, "otto.owner@example.com"));
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Contains("email address", await none.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsJsonAsync("/api/groups", Group("otto.owner@example.com", "Otto.Owner@example.com"))).StatusCode);
        var group = (await (await site.PostAsJsonAsync("/api/groups", Group("Erin.Email@Example.com", "otto.owner@example.com"))).Content.ReadFromJsonAsync<GroupDto>())!;
        // The System Administrator inside the group: its own people must first choose a password, which needs an emailed code.
        var admin = await factory.LoginAsync(ApiFactory.SuperAdminUser, ApiFactory.SuperAdminPassword, group.Id);
        var places = (await admin.GetFromJsonAsync<List<RestaurantDto>>("/api/restaurants"))!;

        // However the address is typed, it is the login.
        var erin = (await SignIn("Erin.Email@example.COM", Pass))!;
        Assert.Equal(("erin.email@example.com", "Erin.Email@Example.com"), (erin.User.Username, erin.User.Email));
        Assert.Null(await SignIn("erin.email@example.com", "not-the-password"));
        // The owner was matched to their restaurant by their address.
        Assert.Equal([places.Single(r => r.Name == "Email Diner").Id], (await SignIn("otto.owner@example.com", Pass))!.User.RestaurantIds);

        // ---- A manager is added the same way.
        var rid = places.First().Id;
        UserRequest Person(string? email, string? username = null, string role = "Manager", string password = Pass) =>
            new() { DisplayName = "Mia Manager", Email = email, Username = username, Password = password, Role = role, RestaurantIds = [rid], Permissions = ["ViewComments"] };
        var made = await admin.PostAsJsonAsync("/api/users", Person("Mia@Example.com"));
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var mia = (await made.Content.ReadFromJsonAsync<UserDto>())!;
        Assert.Equal("mia@example.com", mia.Username);
        Assert.NotNull(await SignIn("mia@example.com", Pass));
        // The same address again, no address, and an address that is not one.
        var again = await admin.PostAsJsonAsync("/api/users", Person("mia@example.com"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("already signs in", await again.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/users", Person(null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/users", Person("not an address"))).StatusCode);

        // When the address changes, what they sign in with changes with it.
        Assert.True((await admin.PutAsJsonAsync($"/api/users/{mia.Id}", Person("mia.new@example.com", password: null!))).IsSuccessStatusCode);
        Assert.Null(await SignIn("mia@example.com", Pass));
        Assert.Equal("mia.new@example.com", (await SignIn("mia.new@example.com", Pass))!.User.Username);

        // ---- A shared team login has no address, so it is the one login that needs a username.
        var noName = await admin.PostAsJsonAsync("/api/users", Person(null, role: "TeamMember"));
        Assert.Equal(HttpStatusCode.BadRequest, noName.StatusCode);
        Assert.Contains("team login needs a login name", await noName.Content.ReadAsStringAsync());
        var team = (await (await admin.PostAsJsonAsync("/api/users", Person(null, "team-email-diner", "TeamMember"))).Content.ReadFromJsonAsync<UserDto>())!;
        Assert.NotNull(await SignIn("team-email-diner", Pass));
        // Editing it without sending the username keeps the one it has.
        Assert.True((await admin.PutAsJsonAsync($"/api/users/{team.Id}", Person(null, role: "TeamMember", password: null!))).IsSuccessStatusCode);
        Assert.NotNull(await SignIn("team-email-diner", Pass));

        // ---- Usernames from before keep working, and the address on the account signs in too. Where one address is
        // on two of them, the password says which.
        var lee = (await (await admin.PostAsJsonAsync("/api/users", Person("shared@example.com", "legacy-lee", password: "LeePass!123"))).Content.ReadFromJsonAsync<UserDto>())!;
        Assert.True((await admin.PostAsJsonAsync("/api/users", Person("shared@example.com", "legacy-lou", password: "LouPass!123"))).IsSuccessStatusCode);
        Assert.Equal("legacy-lee", (await SignIn("legacy-lee", "LeePass!123"))!.User.Username);
        Assert.Equal("legacy-lee", (await SignIn("Shared@example.com", "LeePass!123"))!.User.Username);
        Assert.Equal("legacy-lou", (await SignIn("shared@example.com", "LouPass!123"))!.User.Username);
        Assert.Null(await SignIn("shared@example.com", "NeitherPass!123"));
        // The screens no longer send a username: editing someone who has one from before leaves it working.
        var edited = await admin.PutAsJsonAsync($"/api/users/{lee.Id}", Person("shared@example.com", password: null!));
        Assert.Equal("legacy-lee", (await edited.Content.ReadFromJsonAsync<UserDto>())!.Username);
        Assert.NotNull(await SignIn("legacy-lee", "LeePass!123"));
        Assert.NotNull(await SignIn("shared@example.com", "LeePass!123"));
    }
}
