namespace ElevatedHelperStub;

public static class MessageValidation
{
    public static bool IsProtocolVersionSupported(
        string? protocolVersion,
        string expectedVersion = HelloStatusContract.ProtocolVersion)
    {
        return !string.IsNullOrEmpty(protocolVersion)
            && string.Equals(protocolVersion, expectedVersion, StringComparison.Ordinal);
    }

    public static bool IsWellFormedHello(string nonce)
    {
        return !string.IsNullOrEmpty(nonce)
            && HelloStatusContract.NonceByteCount(nonce) <= HelloStatusContract.MaxHelloNonceBytes;
    }

    public static bool IsWellFormedStatus(string nonce, string status, int payloadByteLength)
    {
        return !string.IsNullOrEmpty(nonce)
            && HelloStatusContract.NonceByteCount(nonce) <= HelloStatusContract.MaxHelloNonceBytes
            && !string.IsNullOrEmpty(status)
            && payloadByteLength > 0
            && payloadByteLength <= HelloStatusContract.MaxStatusPayloadBytes;
    }
}
