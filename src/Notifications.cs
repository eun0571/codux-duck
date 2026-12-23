using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace CoduxDuck {
    // Only opaque event identities are persisted; prompts and answers are never logged.
    static class CompletionEvent {
        public static string Key(string json) {
            Dictionary<string,object> payload;
            try{payload=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);}
            catch(ArgumentException){return null;}catch(InvalidOperationException){return null;}
            object type,thread,turn;
            if(payload==null||!payload.TryGetValue("type",out type)||!(type is string)||
               (string)type!="agent-turn-complete"||!payload.TryGetValue("thread-id",out thread)||
               !payload.TryGetValue("turn-id",out turn)||!(thread is string)||!(turn is string)||
               String.IsNullOrWhiteSpace((string)thread)||String.IsNullOrWhiteSpace((string)turn))return null;
            return Hash(new JavaScriptSerializer().Serialize(new string[]{(string)thread,(string)turn}));
        }
        public static string Hash(string value) {
            using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","").ToLowerInvariant();
        }
        public static string Scope(string directory) {return Hash(Path.GetFullPath(directory).ToUpperInvariant()).Substring(0,24);}
    }

    // Legacy notify has no authoritative task kind. Match only known temporary
    // request envelopes, never an answer keyword, JSON shape, or missing title.
    static class NotificationFilter {
        const string TitleInstructions="Generate a concise, single-line task title of at most 36 characters "+
            "and under five words where possible. Start with an imperative verb. "+
            "Capitalize only the first word unless the user's language, proper nouns, "+
            "acronyms, or code terms require otherwise. Preserve ticket references "+
            "exactly. Write in the user's language. Do not use quotes, markdown, "+
            "or trailing punctuation. Do not answer the request.";

        internal static string InternalRequestKind(Dictionary<string,object> payload) {
            // Temporary structured requests have one input. Do not classify an
            // ordinary conversation merely because an older input resembles one.
            string prompt=null;int count=0;
            foreach(object item in NotificationEvidence.Items(payload,"input-messages")) {
                if(++count>1||!(item is string))return null;
                prompt=(string)item;
            }
            if(count!=1)return null;
            prompt=prompt.Replace("\r\n","\n");
            if(prompt.StartsWith(NotificationEvidence.RecapPrefix+"\n\nSummary:",StringComparison.Ordinal)) {
                int next=prompt.IndexOf("\n\nNext_action:",StringComparison.Ordinal);
                int conversation=prompt.IndexOf("\n\nConversation:\n",StringComparison.Ordinal);
                if(next>NotificationEvidence.RecapPrefix.Length&&conversation>next)return "recap";
            }
            if(prompt.StartsWith(TitleInstructions+"\n\nUser prompt:\n",StringComparison.Ordinal)||
                prompt.StartsWith(TitleInstructions+"\nPrioritize the current task and latest substantive user request.\n\nRecent conversation messages:\n",StringComparison.Ordinal))
                return "thread-title";
            return null;
        }
        public static string SuppressionReason(string json) {
            var payload=NotificationEvidence.Parse(json);
            string kind=InternalRequestKind(payload);
            if(kind!=null)return "internal-"+kind;
            return IntermediateReason(NotificationEvidence.Text(payload,"phase"));
        }
        static string IntermediateReason(string phase) {
            if(phase=="commentary")return "turn-commentary";
            if(phase=="partial_answer")return "turn-partial-answer";
            return null;
        }
        internal static string TurnSuppressionReason(Dictionary<string,object> snapshot) {
            string session=NotificationEvidence.Text(snapshot,"session_kind");
            if(session=="subagent"||session=="internal")return "session-"+session;
            if(NotificationEvidence.Text(snapshot,"status")!="turn-observed")return null;
            if((bool)snapshot["turn_aborted_seen"])return "turn-aborted";
            string phase=NotificationEvidence.Text(snapshot,"notification_phase");
            if(phase!="unknown")return IntermediateReason(phase);
            // Windows can omit the message. Only use a trailing phase once the
            // target turn is complete, so an unflushed final isn't mistaken for progress.
            if(NotificationEvidence.Text(snapshot,"notification_match")!="no-message"||
                !(bool)snapshot["turn_complete_seen"]||(bool)snapshot["final_answer_observed"])return null;
            string response=NotificationEvidence.Text(snapshot,"last_response_phase");
            string agentEvent=NotificationEvidence.Text(snapshot,"last_event_phase");
            if(response=="unknown"||agentEvent=="unknown")return null;
            return IntermediateReason(response)??IntermediateReason(agentEvent);
        }
    }

    sealed class CompletionLease : IDisposable {
        readonly Mutex mutex;readonly bool owned;readonly string marker;
        public readonly bool Accepted;
        public readonly string Decision;
        public CompletionLease(string directory,string key) {
            if(key.Length!=64||key.Any(c=>!Uri.IsHexDigit(c)))throw new ArgumentException("Invalid event key");
            Directory.CreateDirectory(directory);
            mutex=new Mutex(true,"Local\\CoduxDuckEvent_"+CompletionEvent.Scope(directory)+"_"+key,out owned);
            marker=Path.Combine(directory,key+".done");
            bool replay=File.Exists(marker);
            Accepted=owned&&!replay;
            Decision=replay?"already-shown":!owned?"already-running":"new-completion";
        }
        public void MarkShown() {
            if(!Accepted)return;
            File.WriteAllText(marker,DateTime.UtcNow.ToString("o"),new UTF8Encoding(false));
            // Keep a bounded replay history. Active events are also protected by their mutex.
            var files=new DirectoryInfo(Path.GetDirectoryName(marker)).GetFiles("*.done")
                .Where(f=>f.Name.Length==69&&f.Name.Substring(0,64).All(Uri.IsHexDigit))
                .OrderByDescending(f=>f.LastWriteTimeUtc).ToArray();
            for(int i=0;i<files.Length;i++) {
                if(files[i].FullName==marker)continue;
                if(i>=512||files[i].LastWriteTimeUtc<DateTime.UtcNow.AddDays(-30)) {
                    try{files[i].Delete();}catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }
        public void Dispose(){if(owned)mutex.ReleaseMutex();mutex.Dispose();}
    }

    sealed class AudioLease : IDisposable {
        readonly Mutex mutex;readonly bool owned;
        public readonly bool CanPlay;
        public AudioLease(string scope) {
            mutex=new Mutex(false,"Local\\CoduxDuckSound_"+scope);
            try{owned=mutex.WaitOne(0);}catch(AbandonedMutexException){owned=true;}
            CanPlay=owned;
        }
        public void Dispose(){if(owned)mutex.ReleaseMutex();mutex.Dispose();}
    }

    sealed class SpawnSlot : IDisposable {
        Mutex mutex;bool owned;
        public readonly int Index;
        public SpawnSlot(string scope) {
            for(int i=0;i<16;i++) {
                bool created;var candidate=new Mutex(true,"Local\\CoduxDuckSlot_"+scope+"_"+i,out created);
                if(created){mutex=candidate;owned=true;Index=i;return;}
                candidate.Dispose();
            }
            Index=16; // Overflow still shows a duck instead of dropping a completion.
        }
        public void Dispose(){if(owned)mutex.ReleaseMutex();if(mutex!=null)mutex.Dispose();}
    }

    sealed class NotifySettings {
        public string StateDirectory,CodexHome;public string[] Previous;public bool Enabled,Silent;
        public static NotifySettings Load(string path) {
            var data=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(path));
            if(Convert.ToInt32(data["schema"])!=1)throw new InvalidDataException("Unknown duck settings schema");
            var previous=(System.Collections.IEnumerable)data["previous_notify"];
            var argv=new List<string>();foreach(var value in previous) {
                if(!(value is string))throw new InvalidDataException("Notification arguments must be strings");
                argv.Add((string)value);
            }
            object home;data.TryGetValue("codex_home",out home);
            return new NotifySettings{StateDirectory=Path.GetFullPath((string)data["state_directory"]),
                CodexHome=String.IsNullOrWhiteSpace(home as string)?SessionTitle.DefaultHome():(string)home,
                Previous=argv.ToArray(),Enabled=(bool)data["enabled"],Silent=(bool)data["silent"]};
        }
    }

    static class PreviousNotify {
        // Windows argv quoting; never compose a shell command from notification content.
        public static string Quote(string value) {
            var result=new StringBuilder("\"");int slashes=0;
            foreach(char c in value) {
                if(c=='\\'){slashes++;continue;}
                if(c=='\"'){result.Append('\\',slashes*2+1);result.Append(c);}
                else{result.Append('\\',slashes);result.Append(c);}
                slashes=0;
            }
            result.Append('\\',slashes*2);result.Append('"');return result.ToString();
        }
        public static void Forward(string[] argv,string payload) {
            if(argv.Length==0)return;
            var args=argv.Skip(1).Concat(new string[]{payload}).Select(Quote);
            var start=new ProcessStartInfo(argv[0],String.Join(" ",args)) {
                UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
            };
            using(var process=Process.Start(start)){} // Do not wait for another notification handler.
        }
    }

    static class NotificationTests {
        public static void Run(Action<bool,string> check) {
            string root=Path.Combine(Path.GetTempPath(),"codux-duck-test-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                string a="{\"type\":\"agent-turn-complete\",\"thread-id\":\"thread-a\",\"turn-id\":\"1\"}";
                string b=a.Replace("thread-a","thread-b"),c=a.Replace("\"1\"","\"2\"");
                string key=CompletionEvent.Key(a);
                check(key!=CompletionEvent.Key(b)&&key!=CompletionEvent.Key(c),"different sessions and turns have independent ducks");
                check(key==CompletionEvent.Key(a.TrimEnd('}')+",\"last-assistant-message\":\"ignored\"}"),"payload text does not change event identity");
                check(CompletionEvent.Key("{\"type\":\"other\"}")==null,"unrelated events do not create ducks");
                check(CompletionEvent.Key("{broken private payload")==null,"malformed payload is discarded without logging its text");
                check(CompletionEvent.Key("{\"type\":\"agent-turn-complete\",\"thread-id\":\"a\"}")==null,"missing turn identity does not create ducks");
                using(var first=new CompletionLease(root,key))
                using(var duplicate=new CompletionLease(root,key))
                using(var other=new CompletionLease(root,CompletionEvent.Key(b))) {
                    check(first.Accepted&&!duplicate.Accepted&&other.Accepted,"concurrent duplicate is suppressed without blocking another task");
                    first.MarkShown();
                }
                using(var replay=new CompletionLease(root,key))check(!replay.Accepted,"dismissed completion remains deduplicated");
                using(var retry=new CompletionLease(root,CompletionEvent.Key(b)))check(retry.Accepted,"failed window creation can retry");
                string scope=CompletionEvent.Scope(root);
                using(var first=new SpawnSlot(scope))
                using(var second=new SpawnSlot(scope))check(first.Index!=second.Index,"concurrent ducks have distinct spawn offsets");
                bool blocked=false;
                using(var sound=new AudioLease(scope)) {
                    check(sound.CanPlay,"first duck can play sound");
                    var thread=new Thread(()=>{using(var other=new AudioLease(scope))blocked=!other.CanPlay;});
                    thread.Start();thread.Join();
                }
                check(blocked,"concurrent sounds are suppressed");
                using(var next=new AudioLease(scope))check(next.CanPlay,"sound slot is released after playback");

                // Test real Windows argv decoding and forwarding with a harmless recorder.
                string recorder=Path.Combine(root,"forwarded.json");
                string executable=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"CoduxDuck.exe");
                string payload=a.TrimEnd('}')+",\"last-assistant-message\":\"quotes \\\" x; & | \\\\ path \\uD55C\"}";
                PreviousNotify.Forward(new string[]{executable,"--self-test-argv",recorder,"space value","trailing\\"},payload);
                var deadline=Stopwatch.StartNew();while(!File.Exists(recorder)&&deadline.ElapsedMilliseconds<5000)Thread.Sleep(10);
                check(File.Exists(recorder),"previous notifier was launched");
                string[] received=null;
                for(int i=0;i<50;i++) {
                    try{received=new JavaScriptSerializer().Deserialize<string[]>(File.ReadAllText(recorder));break;}
                    catch(IOException){Thread.Sleep(10);}catch(ArgumentException){Thread.Sleep(10);}
                }
                check(received!=null&&received.SequenceEqual(new string[]{"space value","trailing\\",payload}),"previous argv and JSON survive Windows quoting exactly");
            } finally {
                // Only this test's freshly created temp directory is removed.
                if(Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(root,true);
            }
        }
    }
}
