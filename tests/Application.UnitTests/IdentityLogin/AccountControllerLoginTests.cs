using Duende.IdentityServer.Events;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Stores;
using eShop.Identity.API.Models;
using eShop.Identity.API.Services;
using IdentityServerHost.Quickstart.UI;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace eShop.Application.UnitTests.IdentityLogin;

[TestClass]
public class AccountControllerLoginTests
{
    private readonly IPasswordHasher<ApplicationUser> _hasher = Substitute.For<IPasswordHasher<ApplicationUser>>();
    private readonly IUserStore<ApplicationUser> _store = Substitute.For<IUserStore<ApplicationUser>>();
    private readonly IIdentityServerInteractionService _interaction = Substitute.For<IIdentityServerInteractionService>();
    private readonly IEventService _events = Substitute.For<IEventService>();
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly AccountController _controller;

    public AccountControllerLoginTests()
    {
        _userManager = Substitute.For<UserManager<ApplicationUser>>(
            _store, null, _hasher, null, null, null, null, null, null);
        _signInManager = Substitute.For<SignInManager<ApplicationUser>>(
            _userManager,
            Substitute.For<IHttpContextAccessor>(),
            Substitute.For<IUserClaimsPrincipalFactory<ApplicationUser>>(),
            Options.Create(new IdentityOptions()),
            Substitute.For<ILogger<SignInManager<ApplicationUser>>>(),
            Substitute.For<IAuthenticationSchemeProvider>(),
            Substitute.For<IUserConfirmation<ApplicationUser>>());

        var schemes = Substitute.For<IAuthenticationSchemeProvider>();
        schemes.GetAllSchemesAsync().Returns(Task.FromResult<IEnumerable<AuthenticationScheme>>([]));
        _hasher.HashPassword(Arg.Any<ApplicationUser>(), Arg.Any<string>()).Returns("dummy-hash");

        _controller = new AccountController(
            _userManager, _signInManager, _interaction, Substitute.For<IClientStore>(), schemes,
            Substitute.For<IAuthenticationHandlerProvider>(), _events, new UnknownUserPasswordVerifier())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestAborted = _cancellation.Token }
            }
        };
    }

    [TestMethod]
    public async Task UnknownUserAlwaysFailsEvenWhenDummyVerificationReportsMatch()
    {
        _userManager.FindByNameAsync("ghost").Returns(Task.FromResult<ApplicationUser?>(null));
        _hasher.VerifyHashedPassword(Arg.Any<ApplicationUser>(), "dummy-hash", "pw").Returns(PasswordVerificationResult.Success);

        var result = await _controller.Login(new LoginInputModel { Username = "ghost", Password = "pw", ReturnUrl = "/" }, "login");

        Assert.IsInstanceOfType<ViewResult>(result);
        _hasher.Received(1).VerifyHashedPassword(Arg.Any<ApplicationUser>(), "dummy-hash", "pw");
        await _signInManager.DidNotReceiveWithAnyArgs().PasswordSignInAsync(default(ApplicationUser)!, default!, default, default);
        await _signInManager.DidNotReceiveWithAnyArgs().PasswordSignInAsync(default(string)!, default!, default, default);
        await _events.Received(1).RaiseAsync(
            Arg.Is<Event>(e => e is UserLoginFailureEvent && ((UserLoginFailureEvent)e).Username == "ghost"), _cancellation.Token);
        Assert.AreEqual(AccountOptions.InvalidCredentialsErrorMessage, _controller.ModelState[string.Empty]!.Errors.Single().ErrorMessage);
    }

    [TestMethod]
    public async Task KnownUserUsesUserOverloadWithExistingSettingsAndRaisesSuccess()
    {
        var user = new ApplicationUser { Id = "42", UserName = "alice" };
        _userManager.FindByNameAsync("alice").Returns(Task.FromResult<ApplicationUser?>(user));
        _signInManager.PasswordSignInAsync(user, "pw", true, true).Returns(Microsoft.AspNetCore.Identity.SignInResult.Success);

        var url = Substitute.For<IUrlHelper>();
        url.IsLocalUrl("/home").Returns(true);
        _controller.Url = url;

        var result = await _controller.Login(
            new LoginInputModel { Username = "alice", Password = "pw", RememberLogin = true, ReturnUrl = "/home" }, "login");

        Assert.AreEqual("/home", ((RedirectResult)result).Url);
        await _signInManager.Received(1).PasswordSignInAsync(user, "pw", true, true);
        _hasher.DidNotReceiveWithAnyArgs().VerifyHashedPassword(default!, default!, default!);
        await _events.Received(1).RaiseAsync(
            Arg.Is<Event>(e => e is UserLoginSuccessEvent && ((UserLoginSuccessEvent)e).SubjectId == "42"), _cancellation.Token);
    }

    [TestMethod]
    public async Task KnownUserFailureRaisesFailureEvent()
    {
        var user = new ApplicationUser { Id = "42", UserName = "alice" };
        _userManager.FindByNameAsync("alice").Returns(Task.FromResult<ApplicationUser?>(user));
        _signInManager.PasswordSignInAsync(user, "bad", false, true).Returns(Microsoft.AspNetCore.Identity.SignInResult.Failed);

        var result = await _controller.Login(new LoginInputModel { Username = "alice", Password = "bad" }, "login");

        Assert.IsInstanceOfType<ViewResult>(result);
        await _events.Received(1).RaiseAsync(Arg.Is<Event>(e => e is UserLoginFailureEvent), _cancellation.Token);
        _hasher.DidNotReceiveWithAnyArgs().HashPassword(default!, default!);
    }

    [TestMethod]
    public async Task InvalidModelSkipsLookupAndDummyVerification()
    {
        _controller.ModelState.AddModelError("Password", "required");

        var result = await _controller.Login(new LoginInputModel { Username = "ghost" }, "login");

        Assert.IsInstanceOfType<ViewResult>(result);
        await _userManager.DidNotReceiveWithAnyArgs().FindByNameAsync(default!);
        _hasher.DidNotReceiveWithAnyArgs().HashPassword(default!, default!);
    }

    [TestMethod]
    public async Task DummyGenerationFailurePropagatesWithoutRaisingEvents()
    {
        _userManager.FindByNameAsync("ghost").Returns(Task.FromResult<ApplicationUser?>(null));
        _hasher.HashPassword(Arg.Any<ApplicationUser>(), Arg.Any<string>()).Returns(_ => throw new InvalidOperationException("hash"));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _controller.Login(new LoginInputModel { Username = "ghost", Password = "pw" }, "login"));

        await _events.DidNotReceiveWithAnyArgs().RaiseAsync(default!, default);
    }
}
