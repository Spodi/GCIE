using System;
using System.IO;
using System.Runtime.InteropServices.JavaScript;

namespace GCIE.Web
{
    /// <summary>
    /// The file the user picked, as a Stream. Reads only the requested parts, synchronously, so GCIE.Core works without
    /// changes. Only possible in a Web Worker (FileReaderSync).
    /// </summary>
    internal sealed partial class BrowserFileStream : Stream
    {
        private const int BufferSize = 64 * 1024;
        private readonly byte[] buffer = new byte[BufferSize];
        private long bufferStart;
        private int bufferLength;

        public BrowserFileStream(long length)
        {
            Length = length;
        }

        [JSImport("readFile", "worker.js")]
        private static partial int ReadFile([JSMarshalAs<JSType.Number>] long offset, [JSMarshalAs<JSType.MemoryView>] Span<byte> target);

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length { get; }
        public override long Position { get; set; }

        public override int Read(byte[] target, int offset, int count)
        {
            count = (int)Math.Min(count, Length - Position);
            if (count <= 0)
            {
                return 0;
            }
            if (count >= BufferSize)
            {
                int read = ReadFile(Position, target.AsSpan(offset, count));
                Position += read;
                return read;
            }
            // Small reads (headers, single names) come from a buffer: every call into the browser is slow
            if (Position < bufferStart || Position + count > bufferStart + bufferLength)
            {
                bufferStart = Position;
                bufferLength = ReadFile(Position, buffer.AsSpan(0, (int)Math.Min(BufferSize, Length - Position)));
                count = Math.Min(count, bufferLength);
            }
            Array.Copy(buffer, Position - bufferStart, target, offset, count);
            Position += count;
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? Position + offset : Length + offset;
            return Position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] source, int offset, int count) => throw new NotSupportedException();
    }
}
