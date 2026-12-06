using System.Net;
using Duende.IdentityServer.Events;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerHost.Quickstart.UI;

namespace eShop.Application.UnitTests.IdentityLogin;

[TestClass]
public class LoginIntegrationTests
{
    [TestMethod]
    public async Task UnknownUserIsRefusedWithoutCookieAfterOneConfiguredWorkFactorDummyVerification()
    {
        await using var host = await LoginTestHost.StartAsync();

        using var response = await host.PostLoginAsync("ghost", LoginTestHost.KnownPassword);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsFalse(host.HasAuthCookie);
        Assert.IsTrue((await response.Content.ReadAsStringAsync()).Contains(AccountOptions.InvalidCredentialsErrorMessage));
        var verification = host.Hasher.Verifications.Single();
        Assert.AreEqual(host.Hasher.Generated.Single(), verification.Hash);
        Assert.AreNotEqual("user-1", verification.UserId);
        Assert.AreEqual(LoginTestHost.IterationCount, LoginTestHost.ReadIterationCount(verification.Hash));
        await host.Events.Received(1).RaiseAsync(Arg.Is<Event>(e => e is UserLoginFailureEvent), Arg.Any<CancellationToken>());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task UnknownUserHashingFailuresSurfaceWithoutAuthCookie(bool failGeneration)
    {
        await using var host = await LoginTestHost.StartAsync();
        var failure = new InvalidOperationException(failGeneration ? "generation" : "verification");
        if (failGeneration)
        {
            host.Hasher.GenerationFailure = failure;
        }
        else
        {
            host.Hasher.VerificationFailure = failure;
        }

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => host.PostLoginAsync("ghost", LoginTestHost.KnownPassword));

        Assert.AreEqual(failure.Message, exception.Message);
        Assert.IsFalse(host.HasAuthCookie);
        await host.Events.DidNotReceiveWithAnyArgs().RaiseAsync(default!, default);
    }

    [TestMethod]
    public async Task RepeatedUnknownUserAttemptsReuseTheSameDummyHash()
    {
        await using var host = await LoginTestHost.StartAsync();

        (await host.PostLoginAsync("ghost", "a")).Dispose();
        (await host.PostLoginAsync("other-ghost", "b")).Dispose();

        Assert.HasCount(1, host.Hasher.Generated);
        Assert.HasCount(2, host.Hasher.Verifications);
        Assert.AreEqual(1, host.Hasher.Verifications.Select(v => (v.UserId, v.Hash)).Distinct().Count());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task KnownUserSucceedsWithLocalRedirectAndEventPayload(bool rememberLogin)
    {
        await using var host = await LoginTestHost.StartAsync();
        host.Interaction.GetAuthorizationContextAsync("/connect/authorize/callback", Arg.Any<CancellationToken>())
            .Returns(new AuthorizationRequest { RedirectUri = "https://web.test/signin-oidc", Client = new Client { ClientId = "webapp" } });

        using var response = await host.PostLoginAsync(LoginTestHost.KnownUser, LoginTestHost.KnownPassword, rememberLogin, "/connect/authorize/callback");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/connect/authorize/callback", response.Headers.Location!.OriginalString);
        await host.Events.Received(1).RaiseAsync(
            Arg.Is<Event>(e => e is UserLoginSuccessEvent
                && ((UserLoginSuccessEvent)e).Username == LoginTestHost.KnownUser
                && ((UserLoginSuccessEvent)e).SubjectId == "user-1"
                && ((UserLoginSuccessEvent)e).ClientId == "webapp"),
            Arg.Any<CancellationToken>());
        Assert.HasCount(1, host.Hasher.Verifications);
        Assert.AreEqual("user-1", host.Hasher.Verifications.Single().UserId);
        Assert.IsTrue(host.HasAuthCookie);

        var setCookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(".AspNetCore.Identity.Application="));
        Assert.AreEqual(rememberLogin, setCookie.Contains("expires=", StringComparison.OrdinalIgnoreCase));
        using var authorized = await host.GetResponseAsync("/test/authorized");
        Assert.AreEqual(HttpStatusCode.OK, authorized.StatusCode);
        Assert.AreEqual(LoginTestHost.KnownUser, await authorized.Content.ReadAsStringAsync());
    }

    [TestMethod]
    public async Task KnownUserWithoutAuthorizationContextAndLocalReturnUrlSucceeds()
    {
        await using var host = await LoginTestHost.StartAsync();

        using var response = await host.PostLoginAsync(LoginTestHost.KnownUser, LoginTestHost.KnownPassword, returnUrl: "/local");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/local", response.Headers.Location!.OriginalString);
    }

    [TestMethod]
    public async Task ExternalReturnUrlIsRejectedWithoutRedirectWhenAuthorizationContextIsNull()
    {
        await using var host = await LoginTestHost.StartAsync();

        var exception = await Assert.ThrowsExactlyAsync<Exception>(
            () => host.PostLoginAsync(LoginTestHost.KnownUser, LoginTestHost.KnownPassword, returnUrl: "https://evil.example/"));

        Assert.AreEqual("invalid return URL", exception.Message);
    }

    [TestMethod]
    public async Task LockoutThresholdRejectsCorrectPasswordWithoutCookie()
    {
        await using var host = await LoginTestHost.StartAsync(maxFailedAttempts: 3);

        for (var i = 0; i < 3; i++)
        {
            using var failed = await host.PostLoginAsync(LoginTestHost.KnownUser, "wrong");
            Assert.AreEqual(HttpStatusCode.OK, failed.StatusCode);
        }

        using var locked = await host.PostLoginAsync(LoginTestHost.KnownUser, LoginTestHost.KnownPassword);

        Assert.AreEqual(HttpStatusCode.OK, locked.StatusCode);
        Assert.IsFalse(host.HasAuthCookie);
        Assert.IsTrue((await locked.Content.ReadAsStringAsync()).Contains(AccountOptions.InvalidCredentialsErrorMessage));
        await host.Events.Received(4).RaiseAsync(Arg.Is<Event>(e => e is UserLoginFailureEvent), Arg.Any<CancellationToken>());
    }

    [TestMethod]
    public async Task OnlyKnownUserFailuresProduceIdentitySignInDurationMeasurements()
    {
        await using var host = await LoginTestHost.StartAsync();

        (await host.PostLoginAsync("ghost", "wrong")).Dispose();
        Assert.IsEmpty(host.AuthenticateDurations);

        (await host.PostLoginAsync(LoginTestHost.KnownUser, "wrong")).Dispose();

        var measurement = host.AuthenticateDurations.Single();
        Assert.AreEqual("password", measurement["aspnetcore.identity.sign_in.type"]);
        Assert.AreEqual("failure", measurement["aspnetcore.identity.sign_in.result"]);
    }
}
