using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using IdentityServerProject.Configuration;
using IdentityServerProject.Email;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Admin.IntegrationTests.Accounts;

public sealed class SmtpEmailTransportTests : IAsyncLifetime
{
    private readonly SmtpServer _server = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task Should_SendEveryEmailOverOneConnectionAndThenCloseIt()
    {
        await using (SmtpEmailTransport transport = CreateTransport())
        {
            await SendAsync(transport, "a@example.com");
            await SendAsync(transport, "b@example.com");
            await SendAsync(transport, "c@example.com");
        }

        Assert.Equal(["a@example.com", "b@example.com", "c@example.com"], _server.Accepted);
        Assert.Equal(1, _server.Connections);
        Assert.Equal(1, _server.Goodbyes);
    }

    [Theory]
    [InlineData("refused@example.com")]
    [InlineData("dropped@example.com")]
    public async Task Should_OpenANewConnection_When_TheLastEmailFailed(string failing)
    {
        await using SmtpEmailTransport transport = CreateTransport();
        await SendAsync(transport, "a@example.com");

        await Assert.ThrowsAnyAsync<Exception>(() => SendAsync(transport, failing));
        await SendAsync(transport, "b@example.com");

        Assert.Equal(["a@example.com", "b@example.com"], _server.Accepted);
        Assert.Equal(2, _server.Connections);
    }

    [Fact]
    public async Task Should_NotFail_When_ServerIsGoneBeforeTheConnectionIsClosed()
    {
        SmtpEmailTransport transport = CreateTransport();
        await SendAsync(transport, "a@example.com");
        await _server.DisposeAsync();

        await transport.DisposeAsync();

        Assert.Equal(["a@example.com"], _server.Accepted);
    }

    private SmtpEmailTransport CreateTransport() => new(
        Options.Create(new EmailOptions
        {
            Host = "127.0.0.1",
            Port = _server.Port,
            Security = EmailSecurity.None,
            FromAddress = "accounts@example.com"
        }),
        Options.Create(new AccountOptions { ApplicationName = "Contoso" }));

    private static Task SendAsync(IEmailTransport transport, string to) =>
        transport.SendAsync(new EmailMessage(to, "Hello", "Text"), CancellationToken.None);

    /// <summary>Speaks just enough SMTP to accept, refuse or drop an email.</summary>
    private sealed class SmtpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly ConcurrentBag<TcpClient> _clients = [];
        private readonly Task _accepting;
        private int _goodbyes;

        public SmtpServer()
        {
            _listener.Start();
            _accepting = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public ConcurrentQueue<string> Accepted { get; } = new();
        public int Connections => _clients.Count;
        public int Goodbyes => _goodbyes;

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            foreach (TcpClient client in _clients)
                client.Dispose();
            await _accepting;
        }

        private async Task AcceptAsync()
        {
            List<Task> conversations = [];
            try
            {
                while (true)
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync();
                    _clients.Add(client);
                    conversations.Add(TalkAsync(client));
                }
            }
            catch (Exception exception) when (exception is SocketException or InvalidOperationException)
            {
                // The listener was stopped, either while it was waiting or just before it waited again.
                await Task.WhenAll(conversations);
            }
        }

        private async Task TalkAsync(TcpClient client)
        {
            try
            {
                using var reader = new StreamReader(client.GetStream());
                await using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true, NewLine = "\r\n" };
                string recipient = string.Empty;
                await writer.WriteLineAsync("220 test");
                while (await reader.ReadLineAsync() is { } line)
                {
                    string command = line.Split(' ', ':')[0].ToUpperInvariant();
                    if (command == "RCPT")
                        recipient = line.Split('<', '>')[1];

                    switch (command, recipient)
                    {
                        case ("RCPT", "refused@example.com"):
                            await writer.WriteLineAsync("550 No such user");
                            break;
                        case ("RCPT", "dropped@example.com"):
                            return;
                        case ("DATA", _):
                            await writer.WriteLineAsync("354 Go ahead");
                            while (await reader.ReadLineAsync() is not (null or "."))
                            {
                            }

                            Accepted.Enqueue(recipient);
                            await writer.WriteLineAsync("250 Accepted");
                            break;
                        case ("QUIT", _):
                            Interlocked.Increment(ref _goodbyes);
                            await writer.WriteLineAsync("221 Bye");
                            return;
                        default:
                            await writer.WriteLineAsync("250 OK");
                            break;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                // The client or the test ended the connection.
            }
            finally
            {
                client.Dispose();
            }
        }
    }
}
