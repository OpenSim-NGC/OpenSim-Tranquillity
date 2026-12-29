using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;

namespace OSHttpServer;

/// <summary>
/// Used to create and reuse contexts.
/// </summary>
public class HttpContextFactory : IHttpContextFactory
{
    private readonly ConcurrentDictionary<int, HttpClientContext> m_activeContexts = new();
    private readonly ILogWriter m_logWriter;

    /// <summary>
    /// A request have been received from one of the contexts.
    /// </summary>
    public event EventHandler<RequestEventArgs> RequestReceived;

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpContextFactory"/> class.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="bufferSize">Amount of bytes to read from the incoming socket stream.</param>
    /// <param name="factory">Used to create a request parser.</param>
    public HttpContextFactory(ILogWriter writer)
    {
        m_logWriter = writer;
        ContextTimeoutManager.Start();
    }

    /// <summary>
    /// Create a new context.
    /// </summary>
    /// <param name="isSecured">true if socket is running HTTPS.</param>
    /// <param name="endPoint">Client that connected</param>
    /// <param name="stream">Network/SSL stream.</param>
    /// <returns>A context.</returns>
    protected HttpClientContext CreateContext(bool isSecured, IPEndPoint endPoint, Stream stream, Socket sock)
    {
        var context = new HttpClientContext(isSecured, endPoint, stream, m_logWriter, sock);
        context.Disconnected += OnFreeContext;
        context.RequestReceived += OnRequestReceived;

        ContextTimeoutManager.StartMonitoringContext(context);
        m_activeContexts[context.contextID] = context;
        context.Start();
        return context;
    }

    private void OnRequestReceived(object sender, RequestEventArgs e)
    {
        RequestReceived?.Invoke(sender, e);
    }

    private void OnFreeContext(object sender, DisconnectedEventArgs e)
    {
        if (sender is HttpClientContext imp && imp.contextID >= 0)
        {
            m_activeContexts.TryRemove(imp.contextID, out _);
            imp.Close();
        }
    }


    #region IHttpContextFactory Members

    /// <summary>
    /// Create a secure <see cref="IHttpClientContext"/>.
    /// </summary>
    /// <param name="socket">Client socket (accepted by the <see cref="OSHttpListener"/>).</param>
    /// <param name="certificate">HTTPS certificate to use.</param>
    /// <param name="protocol">Kind of HTTPS protocol. Usually TLS or SSL.</param>
    /// <param name="stop">Ends handshakes that are under way.</param>
    /// <returns>
    /// A created <see cref="IHttpClientContext"/>, null if the client did not complete the handshake.
    /// </returns>
    public async Task<IHttpClientContext> CreateSecureContext(Socket socket, SslStreamCertificateContext certificate,
         SslProtocols protocol, CancellationToken stop, RemoteCertificateValidationCallback _clientCallback = null)
    {
        SslStream sslStream = null;
        try
        {
            var remoteEndPoint = (IPEndPoint)socket.RemoteEndPoint;
            sslStream = new SslStream(new NetworkStream(socket, true), false);
            using CancellationTokenSource patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
            patience.CancelAfter(HandshakeTimeout);
            await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = certificate,
                EnabledSslProtocols = protocol,
                ClientCertificateRequired = _clientCallback is not null,
                RemoteCertificateValidationCallback = _clientCallback
            }, patience.Token).ConfigureAwait(false);

            // A handshake that ends while the server stops must not start a connection nobody looks after
            lock (m_shutdownLock)
            {
                if (m_shutDown)
                    throw new OperationCanceledException("The server has stopped");
                return CreateContext(true, remoteEndPoint, sslStream, socket);
            }
        }
        catch (Exception e)
        {
            m_logWriter.Write(this, LogPrio.Error, e.Message);
            if (sslStream is not null)
                sslStream.Close();
            else
                socket.Dispose();
            return null;
        }
    }

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>What a TLS connection starts with. HTTP starts with the letters of a method.</summary>
    private const byte TlsHandshake = 0x16;

    /// <summary>
    /// Create a context for a client that may use HTTP or HTTPS: secure if it starts with a TLS handshake.
    /// </summary>
    /// <param name="socket">Client socket (accepted by the <see cref="OSHttpListener"/>).</param>
    /// <param name="certificate">HTTPS certificate to use.</param>
    /// <param name="protocol">Kind of HTTPS protocol. Usually TLS or SSL.</param>
    /// <param name="stop">Ends the wait for clients that have not sent anything yet.</param>
    /// <returns>A created <see cref="IHttpClientContext"/>, null if the client sent nothing or did not complete the handshake.</returns>
    public async Task<IHttpClientContext> CreateContextForEither(Socket socket, SslStreamCertificateContext certificate,
         SslProtocols protocol, CancellationToken stop)
    {
        try
        {
            byte[] first = new byte[1];
            using CancellationTokenSource patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
            patience.CancelAfter(HandshakeTimeout);
            // Looked at, not taken: whoever reads the connection next starts with it
            if (await socket.ReceiveAsync(first, SocketFlags.Peek, patience.Token).ConfigureAwait(false) > 0)
            {
                if (first[0] == TlsHandshake)
                    return await CreateSecureContext(socket, certificate, protocol, stop).ConfigureAwait(false);

                lock (m_shutdownLock)
                {
                    if (!m_shutDown)
                        return CreateContext(socket);
                }
            }
        }
        catch (Exception e)
        {
            m_logWriter.Write(this, LogPrio.Debug, "No request on a new connection: " + e.Message);
        }
        socket.Dispose();
        return null;
    }

    /// <summary>
    /// Creates a <see cref="IHttpClientContext"/> that handles a connected client.
    /// </summary>
    /// <param name="socket">Client socket (accepted by the <see cref="OSHttpListener"/>).</param>
    /// <returns>
    /// A creates <see cref="IHttpClientContext"/>.
    /// </returns>
    public IHttpClientContext CreateContext(Socket socket)
    {
        var networkStream = new NetworkStream(socket, true);
        var remoteEndPoint = (IPEndPoint)socket.RemoteEndPoint;
        return CreateContext(false, remoteEndPoint, networkStream, socket);
    }

    #endregion

    /// <summary>
    /// Server is shutting down so shut down the factory
    /// </summary>
    public void Shutdown()
    {
        // Give back this factory's share of the shared send thread once, however often Shutdown is called.
        lock (m_shutdownLock)
        {
            if (m_shutDown)
                return;
            m_shutDown = true;
            ContextTimeoutManager.Stop();
        }
    }

    private readonly object m_shutdownLock = new();
    private bool m_shutDown;
}

/// <summary>
/// Used to create <see cref="IHttpClientContext"/>es.
/// </summary>
public interface IHttpContextFactory
{
    /// <summary>
    /// Creates a <see cref="IHttpClientContext"/> that handles a connected client.
    /// </summary>
    /// <param name="socket">Client socket (accepted by the <see cref="OSHttpListener"/>).</param>
    /// <returns>A creates <see cref="IHttpClientContext"/>.</returns>
    IHttpClientContext CreateContext(Socket socket);

    /// <summary>
    /// Create a secure <see cref="IHttpClientContext"/>.
    /// </summary>
    /// <param name="socket">Client socket (accepted by the <see cref="OSHttpListener"/>).</param>
    /// <param name="certificate">HTTPS certificate to use.</param>
    /// <param name="protocol">Kind of HTTPS protocol. Usually TLS or SSL.</param>
    /// <param name="stop">Ends handshakes that are under way.</param>
    /// <returns>A created <see cref="IHttpClientContext"/>, null if the client did not complete the handshake.</returns>
    Task<IHttpClientContext> CreateSecureContext(Socket socket, SslStreamCertificateContext certificate,
         SslProtocols protocol, CancellationToken stop, RemoteCertificateValidationCallback _clientCallback = null);

    /// <summary>
    /// Creates a <see cref="IHttpClientContext"/> for a client that may use HTTP or HTTPS.
    /// </summary>
    /// <param name="socket">Client socket (accepted by the <see cref="OSHttpListener"/>).</param>
    /// <param name="certificate">HTTPS certificate to use.</param>
    /// <param name="protocol">Kind of HTTPS protocol. Usually TLS or SSL.</param>
    /// <param name="stop">Ends the wait for clients that have not sent anything yet.</param>
    /// <returns>A created <see cref="IHttpClientContext"/>, null if the client sent nothing or did not complete the handshake.</returns>
    Task<IHttpClientContext> CreateContextForEither(Socket socket, SslStreamCertificateContext certificate,
         SslProtocols protocol, CancellationToken stop);

    /// <summary>
    /// A request have been received from one of the contexts.
    /// </summary>
    event EventHandler<RequestEventArgs> RequestReceived;

    /// <summary>
    /// Server is shutting down so shut down the factory
    /// </summary>
    void Shutdown();
}