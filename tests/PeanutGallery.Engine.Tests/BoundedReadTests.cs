using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PeanutGallery.Engine;
using Xunit;

namespace PeanutGallery.Engine.Tests;

public class BoundedReadTests
{
	/// <summary>A body of unannounced length that counts how much of it was read.</summary>
	private sealed class Counting(long length) : Stream
	{
		public long Served { get; private set; }

		public override int Read(byte[] buffer, int offset, int count)
		{
			var n = (int)Math.Min(count, length - Served);
			Served += n;
			return n;
		}

		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position { get => Served; set => throw new NotSupportedException(); }
		public override void Flush() { }
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	[Fact]
	public async Task A_body_over_the_limit_is_refused_without_being_read_whole()
	{
		var body = new Counting(64L * 1024 * 1024);

		Assert.Null(await BoundedRead.ReadAsync(body, maxBytes: 1024));
		Assert.True(body.Served < 1024 * 1024, $"read {body.Served} bytes of a body refused at 1024");
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1024)]
	[InlineData(200_000)]
	public async Task A_body_within_the_limit_is_returned_whole(int length)
	{
		var bytes = Enumerable.Range(0, length).Select(i => (byte)i).ToArray();

		Assert.Equal(bytes, await BoundedRead.ReadAsync(new MemoryStream(bytes), maxBytes: 200_000));
	}

	[Fact]
	public async Task One_byte_over_the_limit_is_refused() =>
		Assert.Null(await BoundedRead.ReadAsync(new MemoryStream(new byte[1025]), maxBytes: 1024));
}
