using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System_Monitor.Models;
using System_Monitor.Services;
using Xunit;

namespace SystemMonitor.Tests;

/// <summary>
/// Tests for <see cref="TrustedDownloader"/> transport limits using a fake
/// <see cref="HttpMessageHandler"/> — no network. Uses HashOnly policy so
/// no Authenticode verification runs.
/// </summary>
public sealed class TrustedDownloaderTests
{
    private const string HttpsUrl = "https://example.com/PawnIO_setup.exe";

    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static TrustedDownloader MakeDownloader(HttpMessageHandler handler, long maxBytes = 1024, TimeSpan? timeout = null) =>
        new(handler, timeout ?? TimeSpan.FromSeconds(5), maxBytes);

    [Fact]
    public async Task HappyPath_VerifiedWithOpenStream()
    {
        var payload = new byte[] { 1, 2, 3, 4, 5 };
        var handler = new FakeHttpMessageHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            }));
        var downloader = MakeDownloader(handler);

        var result = await downloader.DownloadAndVerifyAsync(
            HttpsUrl, Sha256Hex(payload), SignerValidationPolicy.HashOnly, null);

        Assert.Equal(PawnIoDownloadOutcome.Verified, result.Outcome);
        Assert.NotNull(result.FilePath);
        Assert.NotNull(result.VerifiedStream);
        Assert.Equal(payload.Length, result.BytesDownloaded);

        // Caller owns the stream; dispose and clean up like the installer does.
        result.VerifiedStream!.Dispose();
        File.Delete(result.FilePath!);
        Directory.Delete(Path.GetDirectoryName(result.FilePath!)!, recursive: true);
    }

    [Fact]
    public async Task OversizeByHeader_RejectedBeforeWrite()
    {
        var payload = new byte[2048]; // > 1024 limit
        var handler = new FakeHttpMessageHandler(_ =>
        {
            var content = new ByteArrayContent(payload);
            content.Headers.ContentLength = payload.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        var downloader = MakeDownloader(handler, maxBytes: 1024);

        var result = await downloader.DownloadAndVerifyAsync(
            HttpsUrl, Sha256Hex(payload), SignerValidationPolicy.HashOnly, null);

        Assert.Equal(PawnIoDownloadOutcome.DownloadError, result.Outcome);
        Assert.Contains("maximum size", result.FailureReason);
        Assert.Null(result.FilePath);
    }

    [Fact]
    public async Task OversizeByStream_RejectedAndPartialDeleted()
    {
        // No Content-Length; stream yields more than the limit.
        var payload = new byte[4096];
        var handler = new FakeHttpMessageHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new MemoryStream(payload)),
            }));
        var downloader = MakeDownloader(handler, maxBytes: 1024);

        var result = await downloader.DownloadAndVerifyAsync(
            HttpsUrl, Sha256Hex(payload), SignerValidationPolicy.HashOnly, null);

        Assert.Equal(PawnIoDownloadOutcome.DownloadError, result.Outcome);
        Assert.Contains("maximum size", result.FailureReason);
        Assert.Null(result.FilePath);
    }

    [Fact]
    public async Task Timeout_ReturnsDownloadError()
    {
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var downloader = MakeDownloader(handler, timeout: TimeSpan.FromMilliseconds(150));

        var result = await downloader.DownloadAndVerifyAsync(
            HttpsUrl, Sha256Hex(new byte[] { 1 }), SignerValidationPolicy.HashOnly, null);

        Assert.Equal(PawnIoDownloadOutcome.DownloadError, result.Outcome);
        Assert.Contains("timed out", result.FailureReason);
        Assert.False(result.WasCancelled);
    }

    [Fact]
    public async Task CallerCancellation_ReturnsCancelled()
    {
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var downloader = MakeDownloader(handler, timeout: TimeSpan.FromSeconds(30));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        var result = await downloader.DownloadAndVerifyAsync(
            HttpsUrl, Sha256Hex(new byte[] { 1 }), SignerValidationPolicy.HashOnly, null, cts.Token);

        Assert.Equal(PawnIoDownloadOutcome.Cancelled, result.Outcome);
        Assert.True(result.WasCancelled);
    }

    [Fact]
    public async Task WrongHash_ReturnsHashMismatchAndDeletesFile()
    {
        var payload = new byte[] { 9, 9, 9 };
        var handler = new FakeHttpMessageHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            }));
        var downloader = MakeDownloader(handler);

        var result = await downloader.DownloadAndVerifyAsync(
            HttpsUrl, Sha256Hex(new byte[] { 1, 2, 3 }), SignerValidationPolicy.HashOnly, null);

        Assert.Equal(PawnIoDownloadOutcome.HashMismatch, result.Outcome);
        Assert.Null(result.FilePath);
        Assert.Null(result.VerifiedStream);
    }

    [Fact]
    public async Task NonHttpsRedirect_Rejected()
    {
        var handler = new FakeHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("http://example.com/PawnIO_setup.exe");
            return Task.FromResult(response);
        });
        var downloader = MakeDownloader(handler);

        var result = await downloader.DownloadAndVerifyAsync(
            HttpsUrl, Sha256Hex(new byte[] { 1 }), SignerValidationPolicy.HashOnly, null);

        Assert.Equal(PawnIoDownloadOutcome.DownloadError, result.Outcome);
        Assert.Contains("non-HTTPS", result.FailureReason);
    }

    [Fact]
    public async Task NonHttpsInitialUrl_Rejected()
    {
        var handler = new FakeHttpMessageHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 1 }),
            }));
        var downloader = MakeDownloader(handler);

        var result = await downloader.DownloadAndVerifyAsync(
            "http://example.com/PawnIO_setup.exe", Sha256Hex(new byte[] { 1 }),
            SignerValidationPolicy.HashOnly, null);

        Assert.Equal(PawnIoDownloadOutcome.DownloadError, result.Outcome);
        Assert.Contains("HTTPS", result.FailureReason);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task HttpsRedirect_Followed()
    {
        var payload = new byte[] { 7, 7, 7, 7 };
        var call = 0;
        var handler = new FakeHttpMessageHandler(_ =>
        {
            call++;
            if (call == 1)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://cdn.example.com/PawnIO_setup.exe");
                return Task.FromResult(redirect);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            });
        });
        var downloader = MakeDownloader(handler);

        var result = await downloader.DownloadAndVerifyAsync(
            HttpsUrl, Sha256Hex(payload), SignerValidationPolicy.HashOnly, null);

        Assert.Equal(PawnIoDownloadOutcome.Verified, result.Outcome);
        Assert.Equal(2, handler.RequestCount);

        result.VerifiedStream!.Dispose();
        File.Delete(result.FilePath!);
        Directory.Delete(Path.GetDirectoryName(result.FilePath!)!, recursive: true);
    }
}

/// <summary>
/// A fake <see cref="HttpMessageHandler"/> with a programmable responder.
/// Records request count so tests can assert no request was made.
/// </summary>
internal sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

    public FakeHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
        : this((req, _) => responder(req))
    {
    }

    public FakeHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        _responder = responder;
    }

    public int RequestCount { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestCount++;
        return _responder(request, cancellationToken);
    }
}
