using System.Security.Cryptography;

namespace eShop.Identity.API.Services;

/// <summary>
/// Verifies a submitted password against a cached hash of a random synthetic password so that
/// login attempts for unknown usernames spend comparable hashing work to attempts for known users.
/// </summary>
public sealed class UnknownUserPasswordVerifier
{
    private readonly object _gate = new();
    private DummyCredential _credential;

    /// <summary>
    /// Hashes <paramref name="password"/> against the dummy credential. The outcome is intentionally not exposed.
    /// The hasher is only used during the call and is not retained.
    /// </summary>
    public void Verify(IPasswordHasher<ApplicationUser> hasher, string password)
    {
        ArgumentNullException.ThrowIfNull(hasher);

        var credential = GetOrCreate(hasher);
        _ = hasher.VerifyHashedPassword(credential.User, credential.Hash, password);
    }

    private DummyCredential GetOrCreate(IPasswordHasher<ApplicationUser> hasher)
    {
        lock (_gate)
        {
            if (_credential is null)
            {
                var user = new ApplicationUser
                {
                    Id = Guid.NewGuid().ToString("N"),
                    UserName = Guid.NewGuid().ToString("N")
                };
                var randomPassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                _credential = new DummyCredential(user, hasher.HashPassword(user, randomPassword));
            }

            return _credential;
        }
    }

    private sealed record DummyCredential(ApplicationUser User, string Hash);
}
