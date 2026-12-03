using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PeanutGallery.Engine;

/// <summary>Reads a stream to its end only while it stays within a byte limit.</summary>
public static class BoundedRead
{
	private const int ChunkBytes = 81920;

	/// <summary>
	/// The stream's bytes, or null as soon as it holds more than <paramref name="maxBytes"/>. At
	/// most one chunk past the limit is read, whatever the stream's length, so a body whose size
	/// was not declared up front cannot be buffered whole before it is refused.
	/// </summary>
	public static async Task<byte[]?> ReadAsync(Stream stream, long maxBytes, CancellationToken ct = default)
	{
		ArgumentNullException.ThrowIfNull(stream);
		using var buffer = new MemoryStream();
		var chunk = new byte[ChunkBytes];
		int read;
		while ((read = await stream.ReadAsync(chunk, ct)) > 0)
		{
			if (buffer.Length + read > maxBytes)
			{
				return null;
			}

			buffer.Write(chunk, 0, read);
		}

		return buffer.ToArray();
	}
}
