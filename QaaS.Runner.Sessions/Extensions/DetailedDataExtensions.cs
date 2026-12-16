using QaaS.Framework.SDK.Extensions;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.MetaDataObjects;
using QaaS.Framework.Serialization.Deserializers;

namespace QaaS.Runner.Sessions.Extensions;

public static class DetailedDataExtensions
{
    /// <summary>
    ///     Adds an index to a detailed data object
    /// </summary>
    public static DetailedData<T> AddIoMatchIndexToDetailedData<T>(this DetailedData<T> data, int index)
    {
        return data with
        {
            MetaData = data.MetaData == null
                ? new MetaData { IoMatchIndex = index }
                : data.MetaData with { IoMatchIndex = index }
        };
    }

    internal static DetailedData<object> IndexedSnapshot(
        this Data<object> data,
        DateTime? timestamp,
        int index,
        Data<object>? metadataSource = null
    )
    {
        var metadata = (metadataSource ?? data).MetaData;
        return new DetailedData<object>
        {
            Timestamp = timestamp ?? DateTime.UtcNow,
            Body = data.Body,
            MetaData =
                metadata == null
                    ? new MetaData { IoMatchIndex = index }
                    : metadata with
                    {
                        IoMatchIndex = index,
                    },
        };
    }

    internal static DetailedData<object> DeserializeAndFilter(
        this DetailedData<object> data,
        DataFilter filter,
        IDeserializer? deserializer,
        Type? deserializeType,
        bool ownsRow = false
    )
    {
        if (deserializer == null)
        {
            // The SDK clone preserves extra fields and custom copy constructors.
            if (data.GetType() != typeof(DetailedData<object>))
                return data.FilterData(filter);
            if (ownsRow && filter is { Body: true, Timestamp: true, MetaData: true })
                return data;
        }

        // Preserve the SDK error for invalid casts and deserialize even if the filter
        // discards the body. Invalid payloads must still fail the action.
        var body =
            deserializer == null ? data.Body : data.DeserializeBody(deserializer, deserializeType);
        return new DetailedData<object>
        {
            Body = filter.Body ? body : null,
            Timestamp = filter.Timestamp ? data.Timestamp : null,
            MetaData = filter.MetaData ? data.MetaData : null,
        };
    }

    internal static object? DeserializeBody(
        this DetailedData<object> data,
        IDeserializer? deserializer,
        Type? deserializeType
    ) =>
        deserializer?.Deserialize(
            data.Body as byte[] ?? data.CastObjectData<byte[]>().Body,
            deserializeType
        );
}
