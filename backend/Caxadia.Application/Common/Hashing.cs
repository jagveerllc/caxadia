using System.Security.Cryptography;
using System.Text;

namespace Caxadia.Application.Common;

public static class Hashing
{
    // Upper-case hex SHA-256 of the UTF-8 text. Post request hashes (idempotency) and chat action digests are stored in
    // this form, so it must never change.
    public static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
