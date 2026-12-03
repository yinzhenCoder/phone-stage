using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Mime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PhoneStage
{
    internal sealed class ScreenStreamFeed : IDisposable
    {
        private const int MaxFrameBytes = 16 * 1024 * 1024;
        private readonly object frameLock = new object();
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly Task reader;
        private Bitmap frame;
        private string status = "正在连接手机…";
        private bool disposed;

        public ScreenStreamFeed(Uri address)
        {
            CancellationToken token = stop.Token;
            reader = Task.Run(() => Receive(StreamEndpoint(address), token));
        }

        public Size FrameSize
        {
            get { lock (frameLock) return frame == null ? Size.Empty : frame.Size; }
        }

        public static Task<Size> ReadFrameSizeAsync(Uri address)
        {
            return Task.Run(() => {
                Size size = Size.Empty;
                try {
                    using (var deadline = new CancellationTokenSource(4500)) {
                        ReadStream(StreamEndpoint(address), deadline.Token, 3000, image => {
                            size = image.Size;
                            return false;
                        });
                    }
                } catch (WebException error) {
                    if (error.Response != null) error.Response.Close();
                } catch (InvalidDataException) { }
                catch (IOException) { }
                catch (FormatException) { }
                return size;
            });
        }

        private static Uri StreamEndpoint(Uri address)
        {
            return address.AbsolutePath == "/" ? new Uri(address, "/mjpeg") : address;
        }

        public bool Draw(Graphics canvas, Rectangle bounds, out string message)
        {
            lock (frameLock) {
                message = status;
                if (frame == null) return false;
                canvas.DrawImage(frame, StageForm.FitFrame(bounds, frame.Size));
                return true;
            }
        }

        private async Task Receive(Uri endpoint, CancellationToken token)
        {
            while (!token.IsCancellationRequested) {
                string message = "等待手机共享画面…";
                try {
                    ReadStream(endpoint, token, 12000, image => {
                        SetFrame(new Bitmap(image), null);
                        return true;
                    });
                } catch (WebException error) {
                    using (var response = error.Response as HttpWebResponse) {
                        if (response != null && (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.Unauthorized))
                            message = "手机要求验证，请恢复观看窗口";
                        else if (response != null && response.StatusCode == HttpStatusCode.NotFound)
                            message = "无法读取直播流，请恢复观看窗口";
                    }
                } catch (InvalidDataException) {
                    message = "无法读取直播流，请恢复观看窗口";
                } catch (IOException) { }
                catch (FormatException) {
                    message = "无法读取直播流，请恢复观看窗口";
                }
                SetFrame(null, message);
                try { await Task.Delay(2500, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        private static void ReadStream(Uri endpoint, CancellationToken token, int readTimeout, Func<Image, bool> receiveFrame)
        {
            var request = (HttpWebRequest)WebRequest.Create(endpoint);
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = 4000;
            request.ReadWriteTimeout = readTimeout;
            using (token.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse()) {
                if (string.IsNullOrWhiteSpace(response.ContentType)) throw new InvalidDataException();
                var type = new ContentType(response.ContentType);
                if (response.StatusCode != HttpStatusCode.OK || type.MediaType != "multipart/x-mixed-replace" || string.IsNullOrEmpty(type.Boundary))
                    throw new InvalidDataException();

                string delimiter = "--" + type.Boundary;
                byte[] buffer = new byte[0];
                using (var stream = new BufferedStream(response.GetResponseStream(), 32768)) {
                    while (!token.IsCancellationRequested) {
                        int length = ReadFrame(stream, delimiter, ref buffer);
                        if (length == 0) return;
                        try {
                            using (var jpeg = new MemoryStream(buffer, 0, length, false))
                            using (var image = Image.FromStream(jpeg))
                                if (!receiveFrame(image)) return;
                        } catch (ArgumentException) {
                            // A malformed JPEG need not interrupt the next complete frame.
                        }
                    }
                }
            }
        }

        private static int ReadFrame(Stream stream, string delimiter, ref byte[] buffer)
        {
            string line = ReadLine(stream);
            if (line == "") line = ReadLine(stream);
            if (line == null || line == delimiter + "--") return 0;
            if (line != delimiter) throw new InvalidDataException();

            int length = 0;
            for (int count = 0; count < 16; count++) {
                line = ReadLine(stream);
                if (line == null) return 0;
                if (line.Length == 0) {
                    if (length <= 0 || length > MaxFrameBytes) throw new InvalidDataException();
                    if (buffer.Length < length) buffer = new byte[Math.Max(length, buffer.Length * 2)];
                    for (int total = 0; total < length;) {
                        int bytes = stream.Read(buffer, total, length - total);
                        if (bytes == 0) return 0;
                        total += bytes;
                    }
                    return length;
                }
                const string lengthHeader = "Content-Length:";
                if (line.StartsWith(lengthHeader, StringComparison.OrdinalIgnoreCase))
                    int.TryParse(line.Substring(lengthHeader.Length).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out length);
            }
            throw new InvalidDataException();
        }

        private static string ReadLine(Stream stream)
        {
            var line = new StringBuilder();
            for (int count = 0; count < 1024; count++) {
                int value = stream.ReadByte();
                if (value < 0) return null;
                if (value == '\n') return line.ToString().TrimEnd('\r');
                line.Append((char)value);
            }
            throw new InvalidDataException();
        }

        private void SetFrame(Bitmap next, string message)
        {
            lock (frameLock) {
                if (disposed) {
                    if (next != null) next.Dispose();
                    return;
                }
                if (frame != null) frame.Dispose();
                frame = next;
                status = message;
            }
        }

        public void Dispose()
        {
            lock (frameLock) {
                if (disposed) return;
                disposed = true;
                if (frame != null) frame.Dispose();
                frame = null;
            }
            stop.Cancel();
            reader.ContinueWith(task => stop.Dispose(), TaskScheduler.Default);
        }
    }
}
