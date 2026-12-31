using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Archiving.Api.Common;
using Archiving.Application.Features.Auth;
using Archiving.Application.Features.Users;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Auth;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Security;
using Archiving.Infrastructure.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Archiving.Tests;

/// <summary>
/// Signing in by account number, with a password the person must replace when an administrator set it
/// (authority meeting 28/12: the employee number is the login, the password is strong and changed by
/// its owner, and nobody needs an e-mail address).
/// </summary>
public class AccountNumberLoginTests
{
    private const string Temporary = "Zq7!vBn2026x";
    private const string Own = "Mine#Strong2027";
    private const long Admin = 1;

    private static AppDbContext NewDb()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.Roles.Add(new Role { Id = 1, Name = "System Administrator" });
        db.Users.Add(new User { Id = Admin, FullName = "مدير النظام", Email = "admin@x", IsActive = true });
        db.UserRoles.Add(new UserRole { UserId = Admin, RoleId = 1 });
        db.SaveChanges();
        return db;
    }

    private static AuthService Auth(AppDbContext db)
    {
        var jwt = Options.Create(new JwtOptions { Key = new string('k', 48) });
        return new AuthService(db, new FakePasswordHasher(), new JwtTokenService(jwt), jwt);
    }

    private static UserAdminService Users(AppDbContext db)
    {
        var me = new MutableCurrentUser { UserId = Admin };
        return new UserAdminService(db, new FakePasswordHasher(), new NoopAuditWriter(), new AccessScope(db, me), me);
    }

    private static CreateUserRequest NewUser(string? number, string? email = null) => new(
        FullName: "موظف تجريبي", Email: email, Password: Temporary,
        FirstName: "موظف", SecondName: null, ThirdName: null, FamilyName: "تجريبي",
        Gender: Gender.Male, NationalId: null, JobTitle: null,
        Clearance: ConfidentialityLevel.Internal, OrgUnitId: null, RoleIds: [], AccountNumber: number);

    private static Task<Application.Common.Models.Result<AuthResponse>> Login(AppDbContext db, string who, string password = Temporary)
        => Auth(db).LoginAsync(new LoginRequest(who, password), null);

    private static bool CarriesChangeClaim(string token) =>
        new JwtSecurityTokenHandler().ReadJwtToken(token).Claims.Any(c => c.Type == JwtTokenService.PasswordChangeClaim);

    // ── Creating the account ──────────────────────────────────────────────────

    [Fact]
    public async Task An_account_needs_a_number_but_no_email()
    {
        var db = NewDb();

        Assert.Contains("رقم الحساب مطلوب", (await Users(db).CreateUserAsync(NewUser(null))).Error);
        var created = await Users(db).CreateUserAsync(NewUser(" emp-104 "));

        Assert.True(created.Succeeded, created.Error);
        Assert.Equal("EMP-104", created.Value!.AccountNumber);
        Assert.Equal(string.Empty, created.Value.Email);
        Assert.True(created.Value.MustChangePassword);
    }

    [Fact]
    public async Task Two_accounts_without_email_and_a_taken_number()
    {
        var db = NewDb();
        Assert.True((await Users(db).CreateUserAsync(NewUser("1001"))).Succeeded);
        Assert.True((await Users(db).CreateUserAsync(NewUser("1002"))).Succeeded);

        Assert.Contains("مستخدم مسبقًا", (await Users(db).CreateUserAsync(NewUser("1001"))).Error);
        Assert.Contains("أرقام وحروف", (await Users(db).CreateUserAsync(NewUser("10 01"))).Error);
        Assert.Contains("غير صالح", (await Users(db).CreateUserAsync(NewUser("1003", "not an address"))).Error);
    }

    // ── Signing in ────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_number_signs_in_whatever_its_case_and_spacing()
    {
        var db = NewDb();
        await Users(db).CreateUserAsync(NewUser("EMP-7"));

        var result = await Login(db, "  emp-7 ");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("EMP-7", result.Value!.User.AccountNumber);
        Assert.True(result.Value.User.MustChangePassword);
        Assert.True(CarriesChangeClaim(result.Value.AccessToken));
    }

    [Fact]
    public async Task A_wrong_password_or_unknown_number_is_refused()
    {
        var db = NewDb();
        await Users(db).CreateUserAsync(NewUser("2001"));

        Assert.False((await Login(db, "2001", "wrong")).Succeeded);
        Assert.False((await Login(db, "2002")).Succeeded);
    }

    [Fact]
    public async Task Older_accounts_still_sign_in_by_email()
    {
        var db = NewDb();
        db.Users.Find(Admin)!.PasswordHash = new FakePasswordHasher().Hash(Temporary);
        db.SaveChanges();

        var result = await Login(db, "admin@x");

        Assert.True(result.Succeeded, result.Error);
        Assert.False(result.Value!.User.MustChangePassword);
        Assert.False(CarriesChangeClaim(result.Value.AccessToken));
    }

    // ── The forced change ─────────────────────────────────────────────────────

    [Fact]
    public async Task Choosing_ones_own_password_lifts_the_requirement()
    {
        var db = NewDb();
        var id = (await Users(db).CreateUserAsync(NewUser("3001"))).Value!.Id;

        var changed = await Auth(db).ChangePasswordAsync(id, Temporary, Own);
        var again = await Login(db, "3001", Own);

        Assert.True(changed.Succeeded, changed.Error);
        Assert.False(again.Value!.User.MustChangePassword);
        Assert.False(CarriesChangeClaim(again.Value.AccessToken));
    }

    [Fact]
    public async Task An_administrator_reset_requires_a_change_and_ends_open_sessions()
    {
        var db = NewDb();
        var id = (await Users(db).CreateUserAsync(NewUser("4001"))).Value!.Id;
        await Auth(db).ChangePasswordAsync(id, Temporary, Own);
        var session = (await Login(db, "4001", Own)).Value!;

        var reset = await Users(db).ResetPasswordAsync(id, Temporary);

        Assert.True(reset.Succeeded, reset.Error);
        Assert.True(db.Users.Single(u => u.Id == id).MustChangePassword);
        Assert.False((await Auth(db).RefreshAsync(new RefreshRequest(session.RefreshToken), null)).Succeeded);
    }

    [Fact]
    public async Task An_unused_temporary_password_stops_working_after_its_days()
    {
        var db = NewDb();
        var id = (await Users(db).CreateUserAsync(NewUser("6001"))).Value!.Id;
        Assert.True((await Login(db, "6001")).Succeeded);

        db.Users.Single(u => u.Id == id).TemporaryPasswordExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        db.SaveChanges();

        Assert.Contains("انتهت صلاحية", (await Login(db, "6001")).Error);
    }

    [Fact]
    public void Generated_one_time_passwords_are_strong_unambiguous_and_differ()
    {
        var made = Enumerable.Range(0, 200).Select(_ => PasswordPolicy.GenerateTemporary()).ToList();

        Assert.All(made, p => Assert.True(PasswordPolicy.IsStrong(p, out _), p));
        Assert.All(made, p => Assert.DoesNotContain(p, c => "0O1lI".Contains(c)));
        Assert.Equal(made.Count, made.Distinct().Count());
    }

    // ── Changing the number ───────────────────────────────────────────────────

    [Fact]
    public async Task The_administrator_gives_an_older_account_a_number()
    {
        var db = NewDb();
        var details = new UpdateUserRequest("مدير", null, null, "النظام", "admin@x", null, AccountNumber: "a-1");

        var updated = await Users(db).UpdateUserAsync(Admin, details);

        Assert.True(updated.Succeeded, updated.Error);
        Assert.Equal("A-1", updated.Value!.AccountNumber);
        // Leaving the number out of a later save keeps it.
        var kept = await Users(db).UpdateUserAsync(Admin, details with { AccountNumber = null });
        Assert.Equal("A-1", kept.Value!.AccountNumber);
    }

    // ── The server-side gate ──────────────────────────────────────────────────

    [Theory]
    [InlineData("/api/documents", true, 403)]
    [InlineData("/api/auth/change-password", true, 200)]
    [InlineData("/api/auth/me", true, 200)]
    [InlineData("/api/branding", true, 200)]
    [InlineData("/api/documents", false, 200)]
    public async Task Until_the_change_only_the_change_is_open(string path, bool mustChange, int expected)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "5") };
        if (mustChange) claims.Add(new Claim(JwtTokenService.PasswordChangeClaim, "1"));
        var ctx = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        ctx.Request.Path = path;
        ctx.Response.Body = new MemoryStream();

        await new PasswordChangeGateMiddleware(c => { c.Response.StatusCode = 200; return Task.CompletedTask; }).InvokeAsync(ctx);

        Assert.Equal(expected, ctx.Response.StatusCode);
    }
}
