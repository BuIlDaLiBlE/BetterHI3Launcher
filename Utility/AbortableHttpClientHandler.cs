using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace BetterHI3Launcher
{
	internal sealed class AbortableHttpClientHandler : HttpClientHandler
	{
		private readonly object activeStreamsLock = new object();
		private readonly List<Stream> activeStreams = new List<Stream>();

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
			if(response.Content != null)
			{
				Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
				var trackedStream = new TrackedStream(stream, this);
				var content = new StreamContent(trackedStream);
				foreach(var header in response.Content.Headers)
				{
					content.Headers.TryAddWithoutValidation(header.Key, header.Value);
				}
				response.Content = content;
				lock(activeStreamsLock)
				{
					activeStreams.Add(trackedStream);
				}
			}
			return response;
		}

		internal void RemoveStream(Stream stream)
		{
			lock(activeStreamsLock)
			{
				activeStreams.Remove(stream);
			}
		}

		internal void AbortActiveStreams()
		{
			Stream[] streams;
			lock(activeStreamsLock)
			{
				streams = activeStreams.ToArray();
				activeStreams.Clear();
			}
			foreach(Stream stream in streams)
			{
				try
				{
					stream.Dispose();
				}
				catch{}
			}
		}

		protected override void Dispose(bool disposing)
		{
			if(disposing)
			{
				AbortActiveStreams();
			}
			base.Dispose(disposing);
		}

		private sealed class TrackedStream : Stream
		{
			private readonly Stream inner;
			private readonly AbortableHttpClientHandler owner;
			private int disposed;

			public TrackedStream(Stream inner, AbortableHttpClientHandler owner)
			{
				this.inner = inner;
				this.owner = owner;
			}

			public override bool CanRead => inner.CanRead;
			public override bool CanSeek => inner.CanSeek;
			public override bool CanWrite => inner.CanWrite;
			public override long Length => inner.Length;
			public override long Position
			{
				get => inner.Position;
				set => inner.Position = value;
			}

			public override void Flush() => inner.Flush();

			public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

			public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
				inner.ReadAsync(buffer, offset, count, cancellationToken);

			public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

			public override void SetLength(long value) => inner.SetLength(value);

			public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

			protected override void Dispose(bool disposing)
			{
				if(disposing && Interlocked.Exchange(ref disposed, 1) == 0)
				{
					owner.RemoveStream(this);
					inner.Dispose();
				}
				base.Dispose(disposing);
			}
		}
	}
}
