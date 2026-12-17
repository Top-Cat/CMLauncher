using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

public class EtagInvalidException : IOException
{
    public readonly string Expected;
    public readonly string Actual;

    public EtagInvalidException(string expected, string actual)
    {
        Expected = expected;
        Actual = actual;
    }
}

public class EtagValidatingStream : Stream
{
    private const int PartSize = 5 * 1024 * 1024;

    private readonly Stream _source;
    private readonly string _etag;
    private readonly int _parts; // 0 => single-part upload (plain MD5)

    private readonly IncrementalHash _outer = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    private readonly IncrementalHash _partHash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    private int _partBytes;
    private int _partCount;
    private bool _validated;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => _source.Length;
    public override long Position
    {
        get => _source.Position;
        set => _source.Position = value;
    }

    public EtagValidatingStream(Stream source, string etag)
    {
        _source = source;

        if (etag.Contains("-"))
        {
            var split = etag.Split('-');
            _etag = split[0];
            int.TryParse(split[1], out _parts);
        }
        else
        {
            _etag = etag;
        }

        // Fail early if we don't understand the etag format
        if (_etag.Length != 32) Fail();
    }

    private void Fail(string actual = "ukn")
    {
        throw new EtagInvalidException(_etag, actual);
    }

    private void FinishPart()
    {
        _outer.AppendData(_partHash.GetHashAndReset());
        _partBytes = 0;
        _partCount++;
    }

    private void Validate()
    {
        if (_validated) return;
        _validated = true;

        if (_parts > 0)
        {
            if (_partBytes > 0) FinishPart(); // trailing partial part

            if (_partCount != _parts) Fail($"parts:{_partCount}");
        }

        var hash = _outer.GetHashAndReset();
        var result = string.Join("", hash.Select(x => x.ToString("x2")));

        if (!result.Equals(_etag, StringComparison.InvariantCultureIgnoreCase)) Fail(result);
    }

    private void Hash(byte[] buffer, int offset, int count)
    {
        if (_parts == 0)
        {
            _outer.AppendData(buffer, offset, count);
            return;
        }

        while (count > 0)
        {
            var n = Math.Min(PartSize - _partBytes, count);
            _partHash.AppendData(buffer, offset, n);
            _partBytes += n;
            offset += n;
            count -= n;

            if (_partBytes == PartSize) FinishPart();
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var c = _source.Read(buffer, offset, count);
        if (c == 0 && count > 0)
        {
            Validate();
            return 0;
        }

        Hash(buffer, offset, c);
        return c;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _outer.Dispose();
            _partHash.Dispose();
            _source.Dispose();
        }
        base.Dispose(disposing);
    }

    public override void Flush() => _source.Flush();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
