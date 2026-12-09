using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.Serialization;

namespace QaaS.Runner.Sessions.Actions.Transactions;

internal interface ITransactionExecutor
{
    bool SupportsSynchronousExecution { get; }

    SerializationType? GetInputCommunicationSerializationType();

    SerializationType? GetOutputCommunicationSerializationType();

    Tuple<DetailedData<object>, DetailedData<object>?> Transact(Data<object> dataToSend);

    Task<Tuple<DetailedData<object>, DetailedData<object>?>> TransactAsync(
        Data<object> dataToSend,
        CancellationToken cancellationToken = default
    );

    Task ConnectAsync(CancellationToken cancellationToken = default);

    Task DisconnectAsync(CancellationToken cancellationToken = default);

    Type ProtocolType { get; }
}

internal sealed class SyncTransactionExecutor(ITransactor transactor) : ITransactionExecutor
{
    public bool SupportsSynchronousExecution => true;

    public Type ProtocolType => transactor.GetType();

    public SerializationType? GetInputCommunicationSerializationType() =>
        transactor.GetInputCommunicationSerializationType();

    public SerializationType? GetOutputCommunicationSerializationType() =>
        transactor.GetOutputCommunicationSerializationType();

    public Tuple<DetailedData<object>, DetailedData<object>?> Transact(Data<object> dataToSend) =>
        transactor.Transact(dataToSend);

    public Task<Tuple<DetailedData<object>, DetailedData<object>?>> TransactAsync(
        Data<object> dataToSend,
        CancellationToken cancellationToken = default
    ) => Task.FromResult(transactor.Transact(dataToSend));

    public Task ConnectAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

internal sealed class AsyncTransactionExecutor(IAsyncTransactor transactor) : ITransactionExecutor
{
    public bool SupportsSynchronousExecution => false;

    public Type ProtocolType => transactor.GetType();

    public SerializationType? GetInputCommunicationSerializationType() =>
        transactor.GetInputCommunicationSerializationType();

    public SerializationType? GetOutputCommunicationSerializationType() =>
        transactor.GetOutputCommunicationSerializationType();

    public Tuple<DetailedData<object>, DetailedData<object>?> Transact(Data<object> dataToSend) =>
        throw new InvalidOperationException("This transaction executor requires asynchronous execution.");

    public Task<Tuple<DetailedData<object>, DetailedData<object>?>> TransactAsync(
        Data<object> dataToSend,
        CancellationToken cancellationToken = default
    ) => transactor.TransactAsync(dataToSend, cancellationToken);

    public Task ConnectAsync(CancellationToken cancellationToken = default) =>
        GetConnectable().ConnectAsync(cancellationToken);

    public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
        GetConnectable().DisconnectAsync(cancellationToken);

    private IAsyncConnectable GetConnectable() =>
        transactor as IAsyncConnectable
        ?? throw new InvalidOperationException(
            $"Asynchronous transactor {transactor.GetType().Name} must implement {nameof(IAsyncConnectable)}."
        );
}
