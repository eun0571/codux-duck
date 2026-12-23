using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CoduxDuck {
    // Broad hints stay separate from the strict internal-request filter.
    // A user can request recap-shaped JSON too.
    static class NotificationEvidence {
        internal const string RecapPrefix="Write a brief catch-up for a user returning to this task. Return JSON with summary and nullable next_action.";
        internal static Dictionary<string,object> Parse(string json) {
            if(String.IsNullOrEmpty(json))return null;
            try{return new JavaScriptSerializer{MaxJsonLength=TurnEvidence.MaxBytes,RecursionLimit=64}
                .Deserialize<Dictionary<string,object>>(json);}
            catch(ArgumentException){return null;}catch(InvalidOperationException){return null;}
        }
        internal static string Text(Dictionary<string,object> value,string key) {
            object item;return value!=null&&value.TryGetValue(key,out item)?item as string:null;
        }
        internal static Dictionary<string,object> Object(Dictionary<string,object> value,string key) {
            object item;return value!=null&&value.TryGetValue(key,out item)?item as Dictionary<string,object>:null;
        }
        internal static IEnumerable Items(Dictionary<string,object> value,string key) {
            object item;
            if(value==null||!value.TryGetValue(key,out item)||item is string)return new object[0];
            return item as IEnumerable??new object[0];
        }
        public static Dictionary<string,object> Describe(Dictionary<string,object> payload) {
            string message=Text(payload,"last-assistant-message");
            bool recapPrompt=false;
            foreach(object input in Items(payload,"input-messages")) {
                string text=input as string;
                if(text!=null&&text.StartsWith(RecapPrefix,StringComparison.Ordinal)&&
                    text.Contains("\nConversation:\n"))recapPrompt=true;
            }
            // Check only keys and value types; never retain the JSON's values.
            var structured=message!=null&&message.Length<=8192?Parse(message):null;
            object next;
            bool recapShape=structured!=null&&structured.Count==2&&Text(structured,"summary")!=null&&
                structured.TryGetValue("next_action",out next)&&(next==null||next is string);
            string start=message==null?"":message.Substring(0,Math.Min(512,message.Length));
            bool heading=Regex.IsMatch(start,@"(?im)^\s*(?:#{1,6}\s*)?(?:\*\*)?(?:recap|summary|\uC694\uC57D)(?:\*\*)?\s*[:\r\n]",
                RegexOptions.CultureInvariant);
            return new Dictionary<string,object>{
                {"message_sha256",message==null?null:CompletionEvent.Hash(message)},
                {"message_utf16_length",message==null?0:message.Length},
                {"message_lines",String.IsNullOrEmpty(message)?0:message.Count(c=>c=='\n')+1},
                {"codex_recap_prompt_match",recapPrompt},{"recap_output_shape",recapShape},
                {"recap_heading_hint",heading},
                {"internal_request_kind",NotificationFilter.InternalRequestKind(payload)},
                {"source_hint",recapPrompt?(recapShape?"codex-recap-prompt-and-output":"codex-recap-prompt"):
                    recapShape?"recap-shaped-output-only":"unclassified"}};
        }
    }

    // Read-only, bounded observations while this duck process is alive. No database,
    // model request, file watcher, polling service, or raw transcript is retained.
    sealed class TurnEvidence {
        internal const int MaxBytes=2*1024*1024;
        readonly string home,thread,turn,messageHash;
        readonly DateTime received;
        string path;
        public TurnEvidence(string codexHome,string payload) {
            home=codexHome;received=DateTime.UtcNow;
            var data=NotificationEvidence.Parse(payload);
            thread=NotificationEvidence.Text(data,"thread-id");turn=NotificationEvidence.Text(data,"turn-id");
            string message=NotificationEvidence.Text(data,"last-assistant-message");
            messageHash=String.IsNullOrEmpty(message)?null:CompletionEvent.Hash(message);
        }
        Dictionary<string,object> Observe() {
            Dictionary<string,object> snapshot;
            try{snapshot=Capture();}
            catch(Exception error){snapshot=new Dictionary<string,object>{{"status","inspection-error"},{"error_type",error.GetType().Name}};}
            snapshot["observed_utc"]=DateTime.UtcNow.ToString("o");
            return snapshot;
        }
        public Dictionary<string,object> BeforeDisplay() {
            var snapshot=Observe();
            string status=NotificationEvidence.Text(snapshot,"status");
            // Notify can race the rollout writer. Retry once without holding the
            // replay mutex, and never wait for task_complete after an exact match.
            if(status=="not-found"||status=="file-unavailable"||status=="turn-not-found-in-window"||
                (status=="turn-observed"&&!(bool)snapshot["turn_complete_seen"]&&!(bool)snapshot["turn_aborted_seen"]&&
                NotificationEvidence.Text(snapshot,"notification_phase")=="unknown")) {
                Thread.Sleep(250);
                return Observe();
            }
            return snapshot;
        }
        public Task Start(LaunchDiagnostics diagnostics,Dictionary<string,object> initial) {
            diagnostics.AddEvidence(initial,false);
            return Task.Factory.StartNew(delegate {
                Thread.Sleep(2000);
                diagnostics.AddEvidence(Observe(),true);
            },CancellationToken.None,TaskCreationOptions.None,TaskScheduler.Default);
        }
        // Only the first record identifies the session. In particular, a fork
        // may contain its parent's messages and a subagent's own final answer.
        static string SessionKind(FileStream stream,Guid threadId) {
            byte[] header=new byte[128*1024];int used=0;
            while(used<header.Length) {
                int read=stream.Read(header,used,Math.Min(4096,header.Length-used));
                if(read==0)break;
                int end=Array.IndexOf(header,(byte)10,used,read);
                used+=read;
                if(end<0)continue;
                var row=NotificationEvidence.Parse(Encoding.UTF8.GetString(header,0,end).TrimStart('\uFEFF'));
                if(NotificationEvidence.Text(row,"type")!="session_meta")break;
                var meta=NotificationEvidence.Object(row,"payload");
                Guid id;
                if(!Guid.TryParseExact(NotificationEvidence.Text(meta,"id"),"D",out id)||id!=threadId)break;
                var source=NotificationEvidence.Object(meta,"source");
                string kind=NotificationEvidence.Text(meta,"thread_source");
                if(kind=="subagent"||(source!=null&&source.ContainsKey("subagent")))return "subagent";
                if(kind=="guardian_review"||kind=="memory_consolidation"||
                    (source!=null&&source.ContainsKey("internal")))return "internal";
                if(kind=="user")return "user";
                break;
            }
            return "unknown";
        }
        internal Dictionary<string,object> Capture() {
            Guid id;
            if(!Guid.TryParseExact(thread,"D",out id)||String.IsNullOrWhiteSpace(turn))
                return new Dictionary<string,object>{{"status","unsupported-identity"}};
            string lookup="cached-path";
            if(path==null)path=FindRollout(home,id.ToString("D"),out lookup);
            if(path==null)return new Dictionary<string,object>{{"status",lookup}};
            try {
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                    string session=SessionKind(stream,id);
                    if(session=="subagent"||session=="internal")
                        return new Dictionary<string,object>{{"status","session-identified"},{"session_kind",session},{"lookup",lookup}};
                    long length=stream.Length,start=Math.Max(0,length-MaxBytes);
                    // Include the preceding newline only if the tail starts on a record boundary.
                    bool boundary=start==0;
                    if(start>0){stream.Position=start-1;boundary=stream.ReadByte()==10;}
                    stream.Position=start;
                    byte[] bytes=new byte[(int)(length-start)];int count=0,read;
                    while(count<bytes.Length&&(read=stream.Read(bytes,count,bytes.Length-count))>0)count+=read;
                    int first=0;
                    if(!boundary){while(first<count&&bytes[first]!=10)first++;if(first<count)first++;}
                    int end=count;while(end>first&&bytes[end-1]!=10)end--;
                    string text=Encoding.UTF8.GetString(bytes,first,end-first);
                    var result=Analyze(text,turn,messageHash,received);
                    result["session_kind"]=session;
                    result["file_bytes"]=length;result["read_bytes"]=count;
                    result["window_truncated"]=start>0;result["incomplete_last_line"]=end<count;
                    result["lookup"]=lookup;return result;
                }
            }catch(UnauthorizedAccessException){return new Dictionary<string,object>{{"status","access-denied"}};}
            catch(IOException){path=null;return new Dictionary<string,object>{{"status","file-unavailable"}};}
        }
        internal static string FindRollout(string codexHome,string id,out string status) {
            status="not-found";bool denied=false,limited=false;
            var clock=Stopwatch.StartNew();int visited=0;
            var queue=new Queue<KeyValuePair<string,int>>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // UUIDv7 embeds the creation date. Most lookups need only this one directory.
            string compact=id.Replace("-","");long milliseconds;
            if(compact.Length==32&&compact[12]=='7'&&Int64.TryParse(compact.Substring(0,12),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out milliseconds)) {
                try {
                    DateTime day=new DateTime(1970,1,1).AddMilliseconds(milliseconds);
                    queue.Enqueue(new KeyValuePair<string,int>(Path.Combine(codexHome,"sessions",day.ToString("yyyy"),day.ToString("MM"),day.ToString("dd")),3));
                }catch(ArgumentOutOfRangeException){}
            }
            queue.Enqueue(new KeyValuePair<string,int>(Path.Combine(codexHome,"sessions"),0));
            queue.Enqueue(new KeyValuePair<string,int>(Path.Combine(codexHome,"archived_sessions"),0));
            while(queue.Count>0) {
                if(++visited>512||clock.ElapsedMilliseconds>300){limited=true;break;}
                var entry=queue.Dequeue();if(!seen.Add(entry.Key))continue;
                try {
                    if((File.GetAttributes(entry.Key)&FileAttributes.ReparsePoint)!=0)continue;
                    foreach(string candidate in Directory.EnumerateFiles(entry.Key,"*-"+id+".jsonl")) {
                        if((File.GetAttributes(candidate)&FileAttributes.ReparsePoint)==0){status="found";return candidate;}
                    }
                    if(entry.Value>=3)continue;
                    foreach(string directory in Directory.EnumerateDirectories(entry.Key)) {
                        if(queue.Count>=512){limited=true;break;}
                        queue.Enqueue(new KeyValuePair<string,int>(directory,entry.Value+1));
                    }
                }catch(UnauthorizedAccessException){denied=true;}catch(DirectoryNotFoundException){}
                catch(FileNotFoundException){}catch(IOException){denied=true;}
            }
            status=limited?"lookup-limit":denied?"lookup-unavailable":"not-found";return null;
        }
        static string Phase(Dictionary<string,object> payload) {
            string phase=NotificationEvidence.Text(payload,"phase");
            return phase=="final_answer"||phase=="commentary"||phase=="partial_answer"?phase:"unknown";
        }
        static void Count(Dictionary<string,int> counts,string phase) {
            int count;counts.TryGetValue(phase,out count);counts[phase]=count+1;
        }
        internal static Dictionary<string,object> Analyze(string jsonl,string target,string hash,DateTime received) {
            string active=null;bool observed=false,started=false,completed=false,aborted=false;
            int malformed=0,compacted=0,contextCompacted=0;
            string completedUtc=null,lastResponse=null,lastEvent=null;double? delay=null;
            var responseCounts=new Dictionary<string,int>();var eventCounts=new Dictionary<string,int>();
            var matches=new HashSet<string>();
            foreach(string line in jsonl.Split('\n')) {
                if(String.IsNullOrWhiteSpace(line))continue;
                var row=NotificationEvidence.Parse(line);
                if(row==null){malformed++;active=null;continue;}
                string kind=NotificationEvidence.Text(row,"type");
                var payload=NotificationEvidence.Object(row,"payload");
                string type=NotificationEvidence.Text(payload,"type");
                string turnId=NotificationEvidence.Text(payload,"turn_id");
                if(kind=="turn_context"||(kind=="event_msg"&&(type=="task_started"||type=="turn_started"))) {
                    // A context without a turn ID is not enough to attribute following messages.
                    active=turnId;
                    if(active==target){observed=true;if(kind=="event_msg")started=true;}
                    continue;
                }
                if(kind=="event_msg"&&(type=="task_complete"||type=="turn_complete"||type=="turn_aborted")) {
                    if(turnId==target) {
                        observed=true;
                        if(type=="turn_aborted")aborted=true;
                        else {
                            completed=true;DateTime stamp;
                            if(DateTime.TryParse(NotificationEvidence.Text(row,"timestamp"),CultureInfo.InvariantCulture,
                                DateTimeStyles.RoundtripKind,out stamp)) {
                                completedUtc=stamp.ToUniversalTime().ToString("o");
                                delay=Math.Round((received-stamp.ToUniversalTime()).TotalMilliseconds);
                            }
                        }
                    }
                    // Missing IDs cannot safely keep the previous turn active either.
                    active=null;continue;
                }
                if(active!=target)continue;
                if(kind=="compacted")compacted++;
                if(kind=="event_msg"&&type=="context_compacted")contextCompacted++;
                string message=null,phase=null;
                if(kind=="response_item"&&type=="message"&&NotificationEvidence.Text(payload,"role")=="assistant") {
                    var parts=new StringBuilder();
                    foreach(object item in NotificationEvidence.Items(payload,"content")) {
                        var content=item as Dictionary<string,object>;
                        if(NotificationEvidence.Text(content,"type")=="output_text")parts.Append(NotificationEvidence.Text(content,"text"));
                    }
                    message=parts.ToString();phase=Phase(payload);lastResponse=phase;Count(responseCounts,phase);
                }else if(kind=="event_msg"&&type=="agent_message") {
                    message=NotificationEvidence.Text(payload,"message");phase=Phase(payload);lastEvent=phase;Count(eventCounts,phase);
                }
                if(hash!=null&&message!=null&&CompletionEvent.Hash(message)==hash)matches.Add(phase);
            }
            return new Dictionary<string,object>{
                {"status",observed?"turn-observed":"turn-not-found-in-window"},
                {"turn_start_seen",started},{"turn_complete_seen",completed},{"turn_aborted_seen",aborted},
                {"completion_utc",completedUtc},{"notify_minus_completion_ms",delay},
                {"response_phases",responseCounts},{"event_phases",eventCounts},
                {"last_response_phase",lastResponse},{"last_event_phase",lastEvent},
                {"final_answer_observed",responseCounts.ContainsKey("final_answer")||eventCounts.ContainsKey("final_answer")},
                {"notification_match",hash==null?"no-message":matches.Count>0?"exact-text-hash":"not-found-in-window"},
                {"notification_phase",matches.Count==1?matches.First():matches.Count>1?"ambiguous":"unknown"},
                {"compacted_records",compacted},{"context_compacted_events",contextCompacted},{"malformed_records",malformed}};
        }
    }
}
