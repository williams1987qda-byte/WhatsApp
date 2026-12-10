using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ChatTranslator
{
    internal sealed class SignalTranslationBridge : IDisposable
    {
        private readonly CancellationTokenSource closing = new CancellationTokenSource();
        private readonly TranslationProviders providers;
        internal volatile bool Active;
        internal string Name { get; } = "ctsignal-" + Guid.NewGuid().ToString("N");

        private readonly object draftGate = new object();
        private string conversation;
        private DateTime conversationSeen;
        private string queuedText;
        private string queuedId;
        private string queuedConversation;
        private DateTime queuedUntil;
        private string confirmedId;

        internal string CurrentConversation
        {
            get { lock (draftGate) return Active && DateTime.UtcNow - conversationSeen < TimeSpan.FromSeconds(3) ? conversation : null; }
        }

        internal string QueueDraft(string targetConversation, string text)
        {
            lock (draftGate)
            {
                if (CurrentConversation != targetConversation || targetConversation == null) return null;
                queuedConversation = targetConversation;
                queuedText = text;
                queuedId = Guid.NewGuid().ToString("N");
                queuedUntil = DateTime.UtcNow.AddSeconds(7);
                return queuedId;
            }
        }

        internal bool WasApplied(string id)
        {
            lock (draftGate) return confirmedId == id;
        }

        internal void CancelDraft(string id)
        {
            lock (draftGate)
            {
                if (queuedId == id) { queuedText = null; queuedId = null; }
            }
        }

        private object PollDraft(Dictionary<string, string> request)
        {
            var current = request["conversation"];
            if (!Guid.TryParse(current, out _)) throw new InvalidDataException();
            lock (draftGate)
            {
                conversation = current;
                conversationSeen = DateTime.UtcNow;
                if (request.TryGetValue("ack", out var ack) && ack == queuedId && current == queuedConversation)
                {
                    confirmedId = ack;
                    queuedText = null;
                    queuedId = null;
                }
                if (queuedText == null || current != queuedConversation || DateTime.UtcNow > queuedUntil ||
                    request["empty"] != "yes")
                    return new { text = "", id = "" };
                return new { text = queuedText, id = queuedId };
            }
        }

        internal SignalTranslationBridge(TranslationProviders providers)
        {
            this.providers = providers;
            var cancellation = closing.Token;
            for (var index = 0; index < 4; index++) _ = Serve(cancellation);
        }

        private async Task Serve(CancellationToken cancellation)
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
                while (!cancellation.IsCancellationRequested)
                {
                    using (var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous, 16384, 16384, security))
                    using (cancellation.Register(pipe.Dispose))
                    {
                        try
                        {
                            await pipe.WaitForConnectionAsync(cancellation).ConfigureAwait(false);
                            using (var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, true))
                            using (var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true))
                            {
                                var json = new JavaScriptSerializer { MaxJsonLength = 30000 };
                                var buffer = new char[1024];
                                var input = new StringBuilder();
                                while (input.Length <= 30000)
                                {
                                    var count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                                    if (count == 0) throw new EndOfStreamException();
                                    var newline = Array.IndexOf(buffer, '\n', 0, count);
                                    input.Append(buffer, 0, newline < 0 ? count : newline);
                                    if (newline >= 0) break;
                                }
                                if (!Active || input.Length > 30000) throw new InvalidDataException();
                                var request = json.Deserialize<Dictionary<string, string>>(input.ToString());
                                if (request.TryGetValue("action", out var action) && action == "poll-draft")
                                {
                                    await writer.WriteAsync(json.Serialize(PollDraft(request))).ConfigureAwait(false);
                                    continue;
                                }
                                var text = request["text"];
                                var source = request["source"];
                                var target = request["target"];
                                if (string.IsNullOrWhiteSpace(text) || text.Length > 4000 || (source != "auto" && source != "zh") ||
                                    !System.Text.RegularExpressions.Regex.IsMatch(target, @"\A[a-z]{2,3}\z"))
                                    throw new InvalidDataException();
                                var translated = await providers.Translate(text, source, target).ConfigureAwait(false);
                                await writer.WriteAsync(json.Serialize(new { text = translated })).ConfigureAwait(false);
                            }
                        }
                        catch (Exception)
                        {
                            // Close this request without exposing provider credentials or message text.
                        }
                    }
                }
            }
        }

        public void Dispose()
        {
            closing.Cancel();
            closing.Dispose();
        }
    }
}
