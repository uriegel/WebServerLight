using CsTools;

namespace WebServerLight.Streams;

class PayloadStream(Memory<byte> payloadBegin, Stream networkStream, long length) : StreamBase
{
    public override bool CanRead => true;

    public override long Length => length;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellation = default)
    {
        var pos = Math.Min(buffer.Length, payloadBegin.Length);
        var copyBuffer = payloadBegin[..pos];
        copyBuffer.CopyTo(buffer);
        payloadRead += pos;
        payloadBegin = payloadBegin[pos..];
        if (pos == 0 && payloadRead == length)
            return pos;

        if (pos == 0 && payloadRead < length)
        {
            var read = await networkStream.ReadAsync(buffer, cancellation);
            payloadRead += read;
            return read;
        }
        else
            return pos;
    }
    
    long payloadRead;    
}