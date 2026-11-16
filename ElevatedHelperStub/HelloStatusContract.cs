using System.Text;

namespace ElevatedHelperStub;

/// <summary>
/// Shared hello/status contract for the managed stub milestone.
/// Pure managed policy types only; no native Windows authentication is established here.
/// </summary>
public static class HelloStatusContract
{
    public const string ProtocolVersion = "1.0";

    public const int MaxHelloNonceBytes = 32;
    public const int MaxStatusPayloadBytes = 1024;

    /// <summary>
    /// The number of bytes the nonce occupies on the wire (UTF-8). The
    /// nonce limit is a byte limit, so it is enforced on the encoded
    /// length, not on the UTF-16 code-unit count of the string.
    /// </summary>
    internal static int NonceByteCount(string nonce) => Encoding.UTF8.GetByteCount(nonce);

    public sealed record HelloMessage(string Nonce)
    {
        public bool IsValid() =>
            !string.IsNullOrEmpty(Nonce) && NonceByteCount(Nonce) <= MaxHelloNonceBytes;
    }

    public sealed record StatusMessage(string Nonce, string Status)
    {
        public bool IsValid(int payloadByteLength) =>
            !string.IsNullOrEmpty(Nonce)
            && NonceByteCount(Nonce) <= MaxHelloNonceBytes
            && !string.IsNullOrEmpty(Status)
            && payloadByteLength > 0
            && payloadByteLength <= MaxStatusPayloadBytes;
    }
}
