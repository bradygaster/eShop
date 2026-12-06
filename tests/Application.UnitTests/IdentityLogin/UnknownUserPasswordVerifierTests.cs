using System.Buffers.Binary;
using System.Reflection;
using eShop.Identity.API.Models;
using eShop.Identity.API.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace eShop.Application.UnitTests.IdentityLogin;

[TestClass]
public class UnknownUserPasswordVerifierTests
{
    [TestMethod]
    public void ProductionRegistrationIsSingletonAcrossScopes()
    {
        var services = new ServiceCollection();
        services.AddUnknownUserLoginProtection();

        Assert.AreEqual(ServiceLifetime.Singleton, services.Single(d => d.ServiceType == typeof(UnknownUserPasswordVerifier)).Lifetime);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        Assert.AreSame(
            first.ServiceProvider.GetRequiredService<UnknownUserPasswordVerifier>(),
            second.ServiceProvider.GetRequiredService<UnknownUserPasswordVerifier>());
    }

    [TestMethod]
    public async Task ConcurrentFirstUseAcrossScopesGeneratesOneHashForOneSyntheticUser()
    {
        var probe = new HasherProbe { BlockHashing = true };
        var services = new ServiceCollection();
        services.AddUnknownUserLoginProtection();
        services.AddScoped<IPasswordHasher<ApplicationUser>>(_ => new ProbeHasher(probe));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        const int callers = 8;
        using var arrival = new Barrier(callers);
        try
        {
            var verifications = Enumerable.Range(0, callers).Select(_ => Task.Factory.StartNew(() =>
            {
                using var scope = provider.CreateScope();
                var verifier = scope.ServiceProvider.GetRequiredService<UnknownUserPasswordVerifier>();
                var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<ApplicationUser>>();
                arrival.SignalAndWait();
                verifier.Verify(hasher, "submitted");
            }, TaskCreationOptions.LongRunning)).ToArray();

            Assert.IsTrue(probe.HashingStarted.Wait(TimeSpan.FromSeconds(10)));
            SpinWait.SpinUntil(() => arrival.ParticipantsRemaining == callers, TimeSpan.FromSeconds(10));
            await Task.Delay(100);
            Assert.AreEqual(1, probe.HashCalls, "Other first requests must wait for the single generation.");

            probe.ReleaseHashing.Set();
            await Task.WhenAll(verifications);
        }
        finally
        {
            probe.ReleaseHashing.Set();
        }

        Assert.AreEqual(1, probe.HashCalls);
        Assert.HasCount(callers, probe.Verifications);
        Assert.IsNotNull(probe.HashedUser);
        Assert.IsTrue(probe.Verifications.All(v => ReferenceEquals(v.User, probe.HashedUser)));
        Assert.IsTrue(probe.Verifications.All(v => v.Hash == probe.GeneratedHash));
    }

    [TestMethod]
    public void MatchingVerifierResultIsIgnored()
    {
        var hasher = Substitute.For<IPasswordHasher<ApplicationUser>>();
        hasher.HashPassword(Arg.Any<ApplicationUser>(), Arg.Any<string>()).Returns("hash");
        hasher.VerifyHashedPassword(Arg.Any<ApplicationUser>(), "hash", "submitted").Returns(PasswordVerificationResult.Success);

        new UnknownUserPasswordVerifier().Verify(hasher, "submitted");

        hasher.Received(1).VerifyHashedPassword(Arg.Any<ApplicationUser>(), "hash", "submitted");
    }

    [TestMethod]
    public void GenerationAndVerificationFailuresPropagate()
    {
        var verifier = new UnknownUserPasswordVerifier();
        var failingGeneration = Substitute.For<IPasswordHasher<ApplicationUser>>();
        failingGeneration.HashPassword(Arg.Any<ApplicationUser>(), Arg.Any<string>()).Returns(_ => throw new InvalidOperationException("generation"));

        Assert.ThrowsExactly<InvalidOperationException>(() => verifier.Verify(failingGeneration, "pw"));

        var failingVerification = Substitute.For<IPasswordHasher<ApplicationUser>>();
        failingVerification.HashPassword(Arg.Any<ApplicationUser>(), Arg.Any<string>()).Returns("hash");
        failingVerification.VerifyHashedPassword(Arg.Any<ApplicationUser>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(_ => throw new InvalidOperationException("verification"));

        Assert.ThrowsExactly<InvalidOperationException>(() => verifier.Verify(failingVerification, "pw"));
    }

    [TestMethod]
    public void RandomPasswordAndHasherAreNotRetained()
    {
        string? randomPassword = null;
        var hasher = Substitute.For<IPasswordHasher<ApplicationUser>>();
        hasher.HashPassword(Arg.Any<ApplicationUser>(), Arg.Do<string>(p => randomPassword = p)).Returns("hash");
        var verifier = new UnknownUserPasswordVerifier();

        verifier.Verify(hasher, "submitted");

        Assert.IsNotNull(randomPassword);
        Assert.AreNotEqual("submitted", randomPassword);
        var retained = new List<object?>();
        foreach (var field in typeof(UnknownUserPasswordVerifier).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
        {
            var value = field.GetValue(verifier);
            retained.Add(value);
            if (value is not null && value.GetType().Name == "DummyCredential")
            {
                retained.AddRange(value.GetType().GetProperties().Select(p => p.GetValue(value)));
            }
        }

        Assert.IsFalse(retained.OfType<string>().Contains(randomPassword));
        Assert.IsFalse(retained.Any(item => ReferenceEquals(item, hasher)));
    }

    [TestMethod]
    public void RealV3HashEncodesConfiguredIterationCount()
    {
        const int iterations = 150_000;
        var real = new PasswordHasher<ApplicationUser>(Options.Create(new PasswordHasherOptions { IterationCount = iterations }));
        var probe = new HasherProbe();

        new UnknownUserPasswordVerifier().Verify(new ProbeHasher(probe, real), "submitted");

        var header = Convert.FromBase64String(probe.GeneratedHash!);
        Assert.AreEqual((byte)0x01, header[0]);
        Assert.AreEqual(iterations, (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(5, 4)));
    }

    private sealed record Verification(ApplicationUser User, string Hash);

    private sealed class HasherProbe
    {
        private readonly object _gate = new();
        private int _hashCalls;
        private readonly List<Verification> _verifications = new();

        public bool BlockHashing { get; init; }
        public ManualResetEventSlim HashingStarted { get; } = new();
        public ManualResetEventSlim ReleaseHashing { get; } = new();
        public int HashCalls => Volatile.Read(ref _hashCalls);
        public ApplicationUser? HashedUser { get; set; }
        public string? GeneratedHash { get; set; }
        public IReadOnlyList<Verification> Verifications { get { lock (_gate) { return _verifications.ToArray(); } } }
        public void Record(Verification verification) { lock (_gate) { _verifications.Add(verification); } }
        public void CountHash() => Interlocked.Increment(ref _hashCalls);
    }

    private sealed class ProbeHasher(HasherProbe probe, IPasswordHasher<ApplicationUser>? inner = null) : IPasswordHasher<ApplicationUser>
    {
        public string HashPassword(ApplicationUser user, string password)
        {
            probe.CountHash();
            if (probe.BlockHashing)
            {
                probe.HashingStarted.Set();
                Assert.IsTrue(probe.ReleaseHashing.Wait(TimeSpan.FromSeconds(10)));
            }

            var hash = inner?.HashPassword(user, password) ?? $"hash-{Guid.NewGuid():N}";
            probe.HashedUser = user;
            probe.GeneratedHash = hash;
            return hash;
        }

        public PasswordVerificationResult VerifyHashedPassword(ApplicationUser user, string hashedPassword, string providedPassword)
        {
            probe.Record(new Verification(user, hashedPassword));
            return PasswordVerificationResult.Failed;
        }
    }
}
