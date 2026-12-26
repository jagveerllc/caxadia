using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Caxadia.Load;

// A minimal OIDC issuer for load tests: a discovery document and the JWKS of its RSA key, and access tokens
// shaped like those of Accounts (iss, aud and azp caxadia, sub, name and the workspaces claim). The backend trusts it with
// Accounts__Issuer=<issuer url> and, for an http:// URL, Development.
// The key is kept in a file and reused: the backend caches the JWKS and asks again at most every few minutes, so a new
// key per run would fail the next run's tokens against a backend that is still up.
public sealed class Issuer
{
    private readonly RSA rsa = RSA.Create(2048);
    private readonly string url, keyId;

    public Issuer(string url, string keyFile)
    {
        this.url = url.TrimEnd('/');
        if (File.Exists(keyFile)) rsa.ImportFromPem(File.ReadAllText(keyFile));
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(keyFile))!);
            File.WriteAllText(keyFile, rsa.ExportRSAPrivateKeyPem());
        }
        keyId = Base64UrlEncoder.Encode(SHA256.HashData(rsa.ExportParameters(false).Modulus!))[..16];
    }

    private string Url => url;

    public object Discovery() => new Dictionary<string, object>
    {
        ["issuer"] = Url,
        ["jwks_uri"] = $"{Url}/jwks",
        ["authorization_endpoint"] = $"{Url}/authorize",
        ["token_endpoint"] = $"{Url}/token",
        ["response_types_supported"] = new[] { "code" },
        ["subject_types_supported"] = new[] { "public" },
        ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
    };

    // Only the public half is published.
    public string Jwks()
    {
        var key = rsa.ExportParameters(false);
        return JsonSerializer.Serialize(new
        {
            keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = keyId, n = Base64UrlEncoder.Encode(key.Modulus), e = Base64UrlEncoder.Encode(key.Exponent) } }
        });
    }

    public string Token(User user, TimeSpan lifetime)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Url,
            Audience = "caxadia",
            IssuedAt = now,
            NotBefore = now.AddMinutes(-1),
            Expires = now.Add(lifetime),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = user.Subject, ["name"] = user.Name, ["azp"] = "caxadia",
                ["workspaces"] = JsonSerializer.Deserialize<JsonElement>(user.Workspaces),
            },
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = keyId }, SecurityAlgorithms.RsaSha256),
        });
    }
}
