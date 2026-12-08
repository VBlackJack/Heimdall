/*
 * Copyright 2026 Julien Bombled
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Heimdall.Core.Discovery;

namespace Heimdall.Core.Tests;

/// <summary>
/// Reading the certificate of a TLS endpoint with <see cref="CartographyEngine.InspectCertificateAsync"/>,
/// against a real server on the loopback interface.
/// </summary>
public sealed class CartographyCertificateInspectionTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(20);

    private const string DnsSan = "server.example.test";
    private const string IpSan = "192.0.2.7";
    private const int RsaKeySize = 2048;
    private const string ExportPassword = "probe";

    [Fact]
    public async Task InspectCertificateAsync_ReadsTheCertificateAndItsSans()
    {
        using var cts = new CancellationTokenSource(Bound);
        using X509Certificate2 certificate = CreateServerCertificate();
        TcpListener? listener = null;
        Task? server = null;
        try
        {
            (listener, int port, server) = StartTlsServer(certificate, cts.Token);

            CertificateInfo? info = await CartographyEngine.InspectCertificateAsync(
                IPAddress.Loopback.ToString(), port, cts.Token);
            await server.WaitAsync(Bound);

            Assert.NotNull(info);
            Assert.Contains(DnsSan, info.SubjectAltNames);
            Assert.Contains(IpSan, info.SubjectAltNames);
            Assert.Equal(certificate.Subject, info.Subject);
            Assert.Equal(certificate.Issuer, info.Issuer);
            Assert.Equal(certificate.GetCertHashString(HashAlgorithmName.SHA256), info.Thumbprint);
            Assert.True(info.NotAfter > info.NotBefore);
            Assert.False(info.IsExpired);
            Assert.False(string.IsNullOrEmpty(info.TlsVersion));
            Assert.False(string.IsNullOrEmpty(info.KeyAlgorithm));
        }
        finally
        {
            // Stopping the listener ends a server still waiting to accept; the task is then awaited
            // before the certificate and the cancellation source it uses are disposed.
            listener?.Stop();
            if (server is not null)
            {
                await cts.CancelAsync();
                await Task.WhenAny(server, Task.Delay(Bound));
            }
        }
    }

    /// <summary>The extension text Windows localizes must never be parsed again to read the SANs.</summary>
    [Fact]
    public void TheCartographyEngine_NeverParsesTheLocalizedExtensionText()
    {
        const string RelativePath = "src/Heimdall.Core/Discovery/CartographyEngine.cs";
        string source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "Heimdall.Core", "Discovery", "CartographyEngine.cs"));

        Assert.False(
            source.Contains(".Format(false)", StringComparison.Ordinal),
            $"{RelativePath} must not call .Format(false): the text of an X509 extension is localized by Windows, " +
            "so parsing it loses the Subject Alternative Names on a non-English system. Use CertInspectorEngine.ExtractSans.");
    }

    [Fact]
    public async Task InspectCertificateAsync_OnAClosedPort_ReturnsNull()
    {
        using var cts = new CancellationTokenSource(Bound);
        int port = ReserveUnusedPort();

        CertificateInfo? info = await CartographyEngine.InspectCertificateAsync(
            IPAddress.Loopback.ToString(), port, cts.Token);

        Assert.Null(info);
    }

    private static X509Certificate2 CreateServerCertificate()
    {
        using RSA rsa = RSA.Create(RsaKeySize);
        CertificateRequest request = new(
            "CN=cartography-cert-test",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        SubjectAlternativeNameBuilder sans = new();
        sans.AddDnsName(DnsSan);
        sans.AddIpAddress(IPAddress.Parse(IpSan));
        request.CertificateExtensions.Add(sans.Build());

        using X509Certificate2 ephemeral = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(1));

        // Re-imported through a PKCS#12 blob because a server handshake needs a key the
        // platform will actually use, which an ephemeral self-signed certificate does not
        // carry on Windows.
        return X509CertificateLoader.LoadPkcs12(
            ephemeral.Export(X509ContentType.Pfx, ExportPassword),
            ExportPassword,
            X509KeyStorageFlags.Exportable);
    }

    private static int ReserveUnusedPort()
    {
        TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Heimdall.slnx")))
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir);
        }

        throw new InvalidOperationException("Heimdall.slnx not found above the test directory.");
    }

    private static (TcpListener Listener, int Port, Task Server) StartTlsServer(
        X509Certificate2 certificate, CancellationToken cancellationToken)
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task server = Task.Run(
            async () =>
            {
                try
                {
                    using TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken);
                    await using NetworkStream stream = client.GetStream();
                    using SslStream tls = new(stream, leaveInnerStreamOpen: true);
                    await tls.AuthenticateAsServerAsync(
                        new SslServerAuthenticationOptions { ServerCertificate = certificate },
                        cancellationToken);
                }
                catch (Exception)
                {
                    // The probe closes as soon as it has the certificate, so the tail of the
                    // exchange failing is the normal ending, not a fault.
                }
                finally
                {
                    listener.Stop();
                }
            },
            cancellationToken);

        return (listener, port, server);
    }
}
