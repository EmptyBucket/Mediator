// MIT License
// 
// Copyright (c) 2022 Alexey Politov
// https://github.com/EmptyBucket/Mediator
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using System.Collections.Concurrent;
using Mediator.Handlers;
using Mediator.Nats.Utils;
using Mediator.Pipes;
using Mediator.Pipes.Utils;
using Mediator.Utils;
using Microsoft.Extensions.DependencyInjection;
using NATS.Client.Core;

namespace Mediator.Nats.Pipes;

public class NatsMqPubPipe : IMulticastPubPipe
{
    private int _isDisposed;
    private readonly INatsConnection _connection;
    private readonly IServiceProvider _serviceProvider;
    private readonly ConcurrentDictionary<PipeConnection<IPubPipe>, (CancellationTokenSource Cts, Task Task)>
        _pipeConnections = new();

    public NatsMqPubPipe(INatsConnection connection, IServiceProvider serviceProvider)
    {
        _connection = connection;
        _serviceProvider = serviceProvider;
    }

    /// <inheritdoc />
    public async Task PassAsync<TMessage>(MessageContext<TMessage> ctx, CancellationToken cancellationToken = default)
    {
        await _connection.ConnectAsync().ConfigureAwait(false);
        var messageProperties = new PropertyBinder<NatsPubOpts>().Bind(ctx.ServiceProps).Build();
        await _connection.PublishAsync(ctx.Route.ToMqSubject(), ctx, opts: messageProperties,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public IEnumerable<PipeConnection<IPubPipe>> GetPubConnections() => _pipeConnections.Keys;

    /// <inheritdoc />
    public PipeConnection<IPubPipe> ConnectOut<TMessage>(IPubPipe pipe, string routingKey = "",
        string connectionName = "", string subscriptionId = "") =>
        ConnectOutAsync<TMessage>(pipe, routingKey, connectionName, subscriptionId, CancellationToken.None).GetAwaiter()
            .GetResult();

    /// <inheritdoc />
    public async Task<PipeConnection<IPubPipe>> ConnectOutAsync<TMessage>(IPubPipe pipe, string routingKey = "",
        string connectionName = "", string subscriptionId = "", CancellationToken cancellationToken = default)
    {
        await _connection.ConnectAsync().ConfigureAwait(false);
        var route = Route.For<TMessage>(routingKey);
        var pipeConnection = ConnectPipe<TMessage>(connectionName, route, pipe, cancellationToken);

        return pipeConnection;
    }

    private PipeConnection<IPubPipe> ConnectPipe<TMessage>(string connectionName, Route route, IPubPipe pipe,
        CancellationToken cancellationToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var task = HandleAsync<TMessage>(pipe, route.ToMqSubject(), cts.Token);
        var pipeConnection = new PipeConnection<IPubPipe>(connectionName, route, pipe, DisconnectPipe,
            DisconnectPipeAsync);
        _pipeConnections.TryAdd(pipeConnection, (cts, task));

        return pipeConnection;
    }

    private void DisconnectPipe(PipeConnection<IPubPipe> pipeConnection) =>
        DisconnectPipeAsync(pipeConnection).GetAwaiter().GetResult();

    private async Task DisconnectPipeAsync(PipeConnection<IPubPipe> pipeConnection)
    {
        if (!_pipeConnections.TryRemove(pipeConnection, out var tuple)) return;

        tuple.Cts.Cancel();

        try
        {
            await tuple.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            tuple.Cts.Dispose();
        }
    }

    private async Task HandleAsync<TMessage>(IPubPipe pipe, string subject, CancellationToken cancellationToken)
    {
        await foreach (var message in _connection.SubscribeAsync<SerializableMessageContext<TMessage>>(subject,
                           cancellationToken: cancellationToken))
        {
            if (message.Data is not { } data) continue;

            await using var serviceScope = _serviceProvider.CreateAsyncScope();
            var ctx = new MessageContext<TMessage>(data.Route, data.Message, data.ServiceProps, data.ExtraProps)
                { DeliveredAt = DateTime.Now, ServiceProvider = serviceScope.ServiceProvider };
            await pipe.PassAsync(ctx, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref _isDisposed, 1, 0) != 0) return;

        foreach (var pipeConnection in _pipeConnections.Keys)
            await pipeConnection.DisposeAsync();
    }
}