
using System;
using System.IO;
using System.Runtime.Serialization.Json;

private static byte[] Serialize<T>(T value)
{
    if (value == null)
        throw new ArgumentNullException("value");

    var serializer = new DataContractJsonSerializer(
        value.GetType());

    using (var stream = new MemoryStream())
    {
        serializer.WriteObject(stream, value);
        return stream.ToArray();
    }
}
