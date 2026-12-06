using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using Duende.IdentityServer.Events;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Stores;
using eShop.Identity.API.Models;
using eShop.Identity.API.Services;
using IdentityServerHost.Quickstart.UI;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace eShop.Application.UnitTests.IdentityLogin;

/// <summary>
/// Real MVC/Identity host around the production account controller, sign-in manager and password hasher,
/// with an in-memory user store and substituted Duende services.
/// </summary>
internal sealed class LoginTestHost : IAsyncDisposable
{
    public const int IterationCount = 150_000;
    public const string KnownUser = "alice";
    public const string KnownPassword = "Pass123$";
    public const string MeterName = "Microsoft.AspNetCore.Identity";
    public const string AuthenticateDurationName = "aspnetcore.identity.sign_in.authenticate.duration";

    private readonly WebApplication _app;
    private readonly MeterListener _listener = new();
    private readonly ConcurrentQueue<IReadOnlyDictionary<string, object?>> _durations = new();
    private readonly Dictionary<string, string> _cookies = new();

    private LoginTestHost(WebApplication app, HttpClient client, InMemoryUserStore store, CountingHasher hasher, IEventService events, IIdentityServerInteractionService interaction)
    {
        _app = app;
        Client = client;
        Store = store;
        Hasher = hasher;
        Events = events;
        Interaction = interaction;
    }

    public HttpClient Client { get; }
    public InMemoryUserStore Store { get; }
    public CountingHasher Hasher { get; }
    public IEventService Events { get; }
    public IIdentityServerInteractionService Interaction { get; }
    public IReadOnlyCollection<IReadOnlyDictionary<string, object?>> AuthenticateDurations => _durations.ToArray();

    public static async Task<LoginTestHost> StartAsync(int maxFailedAttempts = 3)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Environment.ApplicationName = typeof(AccountController).Assembly.GetName().Name!;

        var store = new InMemoryUserStore();
        var events = Substitute.For<IEventService>();
        var interaction = Substitute.For<IIdentityServerInteractionService>();
        var clientStore = Substitute.For<IClientStore>();
        CountingHasher? hasher = null;

        builder.Services.AddControllersWithViews().AddApplicationPart(typeof(AccountController).Assembly);
        builder.Services.AddAntiforgery();
        builder.Services.AddSingleton<IUserStore<ApplicationUser>>(store);
        builder.Services.Configure<PasswordHasherOptions>(o => o.IterationCount = IterationCount);
        builder.Services.AddIdentityCore<ApplicationUser>(o =>
        {
            o.Lockout.MaxFailedAccessAttempts = maxFailedAttempts;
            o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
        }).AddSignInManager();
        builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(events);
        builder.Services.AddSingleton(interaction);
        builder.Services.AddSingleton(clientStore);
        builder.Services.AddUnknownUserLoginProtection();

        // Decorate the real configured hasher so the host observes every hash and verification.
        builder.Services.AddSingleton<IPasswordHasher<ApplicationUser>>(sp =>
            hasher = new CountingHasher(new PasswordHasher<ApplicationUser>(sp.GetRequiredService<IOptions<PasswordHasherOptions>>())));

        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/test/antiforgery", (HttpContext context, IAntiforgery antiforgery) => antiforgery.GetAndStoreTokens(context).RequestToken);
        app.MapGet("/test/authorized", (HttpContext context) => context.User.Identity?.Name).RequireAuthorization();
        app.MapDefaultControllerRoute();
        await app.StartAsync();

        hasher = (CountingHasher)app.Services.GetRequiredService<IPasswordHasher<ApplicationUser>>();
        var host = new LoginTestHost(app, app.GetTestClient(), store, hasher, events, interaction);
        host.StartMeterListener(app.Services.GetRequiredService<IMeterFactory>());

        var known = new ApplicationUser { Id = "user-1", UserName = KnownUser, NormalizedUserName = KnownUser.ToUpperInvariant(), LockoutEnabled = true };
        known.PasswordHash = hasher.HashPassword(known, KnownPassword);
        store.Add(known);
        hasher.Reset();
        return host;
    }

    public async Task<HttpResponseMessage> PostLoginAsync(string username, string password, bool rememberLogin = false, string? returnUrl = "/")
    {
        var token = await GetAsync("/test/antiforgery");
        var form = new Dictionary<string, string>
        {
            ["Username"] = username,
            ["Password"] = password,
            ["RememberLogin"] = rememberLogin ? "true" : "false",
            ["button"] = "login",
            ["__RequestVerificationToken"] = token
        };
        if (returnUrl is not null)
        {
            form["ReturnUrl"] = returnUrl;
        }

        return await SendAsync(HttpMethod.Post, "/Account/Login", new FormUrlEncodedContent(form));
    }

    public async Task<string> GetAsync(string path)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null);
        return await response.Content.ReadAsStringAsync();
    }

    public Task<HttpResponseMessage> GetResponseAsync(string path) => SendAsync(HttpMethod.Get, path, null);

    public bool HasAuthCookie => _cookies.ContainsKey(".AspNetCore.Identity.Application");

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (_cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));
        }

        var response = await Client.SendAsync(request);
        if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            foreach (var setCookie in setCookies)
            {
                var header = SetCookieHeaderValue.Parse(setCookie);
                if (string.IsNullOrEmpty(header.Value.Value) || header.Expires < DateTimeOffset.UtcNow)
                {
                    _cookies.Remove(header.Name.Value!);
                }
                else
                {
                    _cookies[header.Name.Value!] = header.Value.Value!;
                }
            }
        }

        return response;
    }

    private void StartMeterListener(IMeterFactory factory)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == MeterName
                && ReferenceEquals(instrument.Meter.Scope, factory)
                && instrument.Name == AuthenticateDurationName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
        {
            var copy = new Dictionary<string, object?>();
            foreach (var tag in tags)
            {
                copy[tag.Key] = tag.Value;
            }

            _durations.Enqueue(copy);
        });
        _listener.Start();
    }

    public static int ReadIterationCount(string hash)
    {
        var bytes = Convert.FromBase64String(hash);
        Assert.AreEqual((byte)0x01, bytes[0], "Expected an Identity V3 hash.");
        return (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(5, 4));
    }

    public async ValueTask DisposeAsync()
    {
        _listener.Dispose();
        Client.Dispose();
        await _app.DisposeAsync();
    }
}

internal sealed class CountingHasher(IPasswordHasher<ApplicationUser> inner) : IPasswordHasher<ApplicationUser>
{
    private readonly ConcurrentQueue<(string UserId, string Hash)> _verifications = new();
    private readonly ConcurrentQueue<string> _generated = new();

    public IReadOnlyCollection<(string UserId, string Hash)> Verifications => _verifications.ToArray();
    public IReadOnlyCollection<string> Generated => _generated.ToArray();
    public Exception? GenerationFailure { get; set; }
    public Exception? VerificationFailure { get; set; }

    public void Reset()
    {
        _verifications.Clear();
        _generated.Clear();
    }

    public string HashPassword(ApplicationUser user, string password)
    {
        if (GenerationFailure is not null)
        {
            throw GenerationFailure;
        }

        var hash = inner.HashPassword(user, password);
        _generated.Enqueue(hash);
        return hash;
    }

    public PasswordVerificationResult VerifyHashedPassword(ApplicationUser user, string hashedPassword, string providedPassword)
    {
        _verifications.Enqueue((user.Id, hashedPassword));
        if (VerificationFailure is not null)
        {
            throw VerificationFailure;
        }

        return inner.VerifyHashedPassword(user, hashedPassword, providedPassword);
    }
}

internal sealed class InMemoryUserStore : IUserPasswordStore<ApplicationUser>, IUserLockoutStore<ApplicationUser>
{
    private readonly ConcurrentDictionary<string, ApplicationUser> _users = new();

    public void Add(ApplicationUser user) => _users[user.NormalizedUserName!] = user;

    public Task<string> GetUserIdAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.Id);
    public Task<string?> GetUserNameAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.UserName);
    public Task SetUserNameAsync(ApplicationUser user, string? userName, CancellationToken ct) { user.UserName = userName; return Task.CompletedTask; }
    public Task<string?> GetNormalizedUserNameAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.NormalizedUserName);
    public Task SetNormalizedUserNameAsync(ApplicationUser user, string? normalizedName, CancellationToken ct) { user.NormalizedUserName = normalizedName; return Task.CompletedTask; }
    public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken ct) { Add(user); return Task.FromResult(IdentityResult.Success); }
    public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(IdentityResult.Success);
    public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken ct) { _users.TryRemove(user.NormalizedUserName!, out _); return Task.FromResult(IdentityResult.Success); }
    public Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken ct) => Task.FromResult(_users.Values.FirstOrDefault(u => u.Id == userId));
    public Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken ct) => Task.FromResult(_users.GetValueOrDefault(normalizedUserName));
    public Task SetPasswordHashAsync(ApplicationUser user, string? passwordHash, CancellationToken ct) { user.PasswordHash = passwordHash; return Task.CompletedTask; }
    public Task<string?> GetPasswordHashAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.PasswordHash);
    public Task<bool> HasPasswordAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.PasswordHash is not null);
    public Task<DateTimeOffset?> GetLockoutEndDateAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.LockoutEnd);
    public Task SetLockoutEndDateAsync(ApplicationUser user, DateTimeOffset? lockoutEnd, CancellationToken ct) { user.LockoutEnd = lockoutEnd; return Task.CompletedTask; }
    public Task<int> IncrementAccessFailedCountAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(++user.AccessFailedCount);
    public Task ResetAccessFailedCountAsync(ApplicationUser user, CancellationToken ct) { user.AccessFailedCount = 0; return Task.CompletedTask; }
    public Task<int> GetAccessFailedCountAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.AccessFailedCount);
    public Task<bool> GetLockoutEnabledAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.LockoutEnabled);
    public Task SetLockoutEnabledAsync(ApplicationUser user, bool enabled, CancellationToken ct) { user.LockoutEnabled = enabled; return Task.CompletedTask; }
    public void Dispose() { }
}
