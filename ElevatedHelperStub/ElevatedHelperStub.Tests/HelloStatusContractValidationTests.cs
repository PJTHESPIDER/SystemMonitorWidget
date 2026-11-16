using Xunit;
using ElevatedHelperStub;

namespace ElevatedHelperStub.Tests;

public class HelloStatusContractValidationTests
{
    [Fact]
    public void Accepts_Valid_Hello()
    {
        var message = new HelloStatusContract.HelloMessage("1234567890abcdef1234567890abcdef");

        Assert.True(message.IsValid());
        Assert.True(MessageValidation.IsWellFormedHello(message.Nonce));
    }

    [Fact]
    public void Rejects_Wrong_Protocol_Version()
    {
        Assert.False(MessageValidation.IsProtocolVersionSupported("9.9", HelloStatusContract.ProtocolVersion));
    }

    [Fact]
    public void Rejects_Oversized_Message()
    {
        var oversized = new string('a', HelloStatusContract.MaxStatusPayloadBytes + 1);

        Assert.False(MessageValidation.IsWellFormedStatus("1234567890abcdef1234567890abcdef", "ok", oversized.Length));
    }

    [Fact]
    public void Rejects_Malformed_Hello()
    {
        Assert.False(MessageValidation.IsWellFormedHello(string.Empty));
        Assert.False(MessageValidation.IsWellFormedHello(new string('a', HelloStatusContract.MaxHelloNonceBytes + 1)));
    }

    [Fact]
    public void Rejects_Malformed_Status()
    {
        Assert.False(MessageValidation.IsWellFormedStatus("1234567890abcdef1234567890abcdef", string.Empty, 10));
        Assert.False(MessageValidation.IsWellFormedStatus("1234567890abcdef1234567890abcdef", "ok", 0));
    }

    [Fact]
    public void Hello_Accepts_Nonce_At_Exact_Byte_Limit()
    {
        var nonce = new string('a', HelloStatusContract.MaxHelloNonceBytes);

        Assert.True(new HelloStatusContract.HelloMessage(nonce).IsValid());
        Assert.True(MessageValidation.IsWellFormedHello(nonce));
    }

    [Fact]
    public void Hello_Rejects_Nonce_One_Byte_Over_Limit()
    {
        var nonce = new string('a', HelloStatusContract.MaxHelloNonceBytes + 1);

        Assert.False(new HelloStatusContract.HelloMessage(nonce).IsValid());
        Assert.False(MessageValidation.IsWellFormedHello(nonce));
    }

    [Fact]
    public void Hello_Rejects_MultiByte_Nonce_Whose_Byte_Count_Exceeds_Limit()
    {
        // 17 two-byte characters = 34 UTF-8 bytes, which exceeds the
        // 32-byte limit even though the string is only 17 code units long.
        var nonce = new string('\u00e9', 17);

        Assert.Equal(34, System.Text.Encoding.UTF8.GetByteCount(nonce));
        Assert.False(new HelloStatusContract.HelloMessage(nonce).IsValid());
        Assert.False(MessageValidation.IsWellFormedHello(nonce));
    }

    [Fact]
    public void Hello_Accepts_MultiByte_Nonce_At_Exact_Byte_Limit()
    {
        // 16 two-byte characters = 32 UTF-8 bytes, exactly the limit.
        var nonce = new string('\u00e9', 16);

        Assert.Equal(32, System.Text.Encoding.UTF8.GetByteCount(nonce));
        Assert.True(new HelloStatusContract.HelloMessage(nonce).IsValid());
        Assert.True(MessageValidation.IsWellFormedHello(nonce));
    }

    [Fact]
    public void Status_Accepts_Nonce_At_Exact_Byte_Limit()
    {
        var nonce = new string('a', HelloStatusContract.MaxHelloNonceBytes);

        Assert.True(new HelloStatusContract.StatusMessage(nonce, "ok").IsValid(10));
        Assert.True(MessageValidation.IsWellFormedStatus(nonce, "ok", 10));
    }

    [Fact]
    public void Status_Rejects_Nonce_One_Byte_Over_Limit()
    {
        var nonce = new string('a', HelloStatusContract.MaxHelloNonceBytes + 1);

        Assert.False(new HelloStatusContract.StatusMessage(nonce, "ok").IsValid(10));
        Assert.False(MessageValidation.IsWellFormedStatus(nonce, "ok", 10));
    }

    [Fact]
    public void Status_Rejects_MultiByte_Nonce_Whose_Byte_Count_Exceeds_Limit()
    {
        var nonce = new string('\u00e9', 17);

        Assert.False(new HelloStatusContract.StatusMessage(nonce, "ok").IsValid(10));
        Assert.False(MessageValidation.IsWellFormedStatus(nonce, "ok", 10));
    }

    [Fact]
    public void Status_Accepts_MultiByte_Nonce_At_Exact_Byte_Limit()
    {
        var nonce = new string('\u00e9', 16);

        Assert.True(new HelloStatusContract.StatusMessage(nonce, "ok").IsValid(10));
        Assert.True(MessageValidation.IsWellFormedStatus(nonce, "ok", 10));
    }

    [Fact]
    public void Status_Accepts_Payload_At_Exact_Byte_Limit()
    {
        Assert.True(new HelloStatusContract.StatusMessage("1234567890abcdef1234567890abcdef", "ok").IsValid(HelloStatusContract.MaxStatusPayloadBytes));
        Assert.True(MessageValidation.IsWellFormedStatus("1234567890abcdef1234567890abcdef", "ok", HelloStatusContract.MaxStatusPayloadBytes));
    }

    [Fact]
    public void Status_Rejects_Payload_One_Byte_Over_Limit()
    {
        Assert.False(new HelloStatusContract.StatusMessage("1234567890abcdef1234567890abcdef", "ok").IsValid(HelloStatusContract.MaxStatusPayloadBytes + 1));
        Assert.False(MessageValidation.IsWellFormedStatus("1234567890abcdef1234567890abcdef", "ok", HelloStatusContract.MaxStatusPayloadBytes + 1));
    }

}
