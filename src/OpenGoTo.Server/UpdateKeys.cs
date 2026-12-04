namespace OpenGoTo.Server;

/// <summary>
/// The public keys an update's manifest must be signed with (ECDSA P-256, SHA-256) before the server
/// installs it. The release workflow signs with the primary key's private half, kept as the
/// UPDATE_SIGNING_KEY secret on GitHub. The spare's private half is kept offline: if the primary is
/// lost or leaked, releases are signed with the spare, and the next version drops the primary and
/// adds a new spare. Servers already out there trust both, so they keep updating.
/// </summary>
public static class UpdateKeys
{
    public static readonly IReadOnlyList<string> Trusted =
    [
        // primary
        """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEgKLWbMGySrgZH9ItPBn7ixOfnNae
        zZQj3ZAbxh7ooE7oi5VQG7Y1kCh3AVa9z340aGJyI4dXahGIDlk9GkR3CQ==
        -----END PUBLIC KEY-----
        """,
        // spare
        """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEYrw0jcsicKrkSAWr3zbmC8K+3M5l
        Vh9dNCQyvrR6B1K2dFplSQ7DUM5Y7rYhNaOxK/GNIDMc1AQpLeRAIkzwCQ==
        -----END PUBLIC KEY-----
        """,
    ];
}
