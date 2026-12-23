using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CoduxDuck {
    static class TurnEvidenceTests {
        const string ThreadId="019b0000-0000-7000-8000-000000000001";
        const string Answer="PRIVATE_ANSWER_SENTINEL \uD55C\uAE00";
        static readonly DateTime Received=new DateTime(2026,12,7,1,0,0,DateTimeKind.Utc);
        static string Json(object value){return new JavaScriptSerializer().Serialize(value);}
        static string Row(string type,object payload) {
            return Json(new {type,payload,timestamp=Received.AddMilliseconds(250).ToString("o")})+"\n";
        }
        static string Event(string type,string turn){return Row("event_msg",new {type,turn_id=turn});}
        static string Message(string phase,string text) {
            return Row("response_item",new {type="message",role="assistant",phase,content=new[]{new{type="output_text",text}}});
        }
        static string Notify(string text) {
            return Json(new Dictionary<string,object>{{"type","agent-turn-complete"},{"thread-id",ThreadId},{"turn-id","target"},
                {"cwd","C:/PRIVATE_DIRECTORY"},{"input-messages",new[]{"PRIVATE_PROMPT_SENTINEL"}},{"last-assistant-message",text}});
        }
        static Dictionary<string,object> Analyze(string text,string message) {
            return TurnEvidence.Analyze(text,"target",message==null?null:CompletionEvent.Hash(message),Received);
        }
        static string Phase(Dictionary<string,object> value){return (string)value["notification_phase"];}
        static string ReadShared(string path) {
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new StreamReader(stream,Encoding.UTF8))return reader.ReadToEnd();
        }
        public static void Run(Action<bool,string> check) {
            string start=Event("task_started","target"),end=Event("task_complete","target");
            string progress=Message("commentary","Working on it"),final=Message("final_answer",Answer);
            string agent=Row("event_msg",new {type="agent_message",phase="final_answer",message=Answer});
            var complete=Analyze(start+progress+final+agent+end,Answer);
            check(Phase(complete)=="final_answer"&&(bool)complete["turn_complete_seen"]&&
                (bool)complete["turn_start_seen"]&&(bool)complete["final_answer_observed"],"final phase is tied to the notification turn and exact message hash");
            check(((Dictionary<string,int>)complete["response_phases"]).Values.Sum()==2&&
                ((Dictionary<string,int>)complete["event_phases"]).Values.Sum()==1,
                "response and event streams stay separate instead of double-counting messages");
            check((double)complete["notify_minus_completion_ms"]==-250,"notify may precede the persisted completion marker");

            var commentary=Analyze(start+Message("commentary",Answer)+end,Answer);
            check(Phase(commentary)=="commentary"&&!(bool)commentary["final_answer_observed"],"commentary-only completed turn stays commentary");
            var trailing=Analyze(start+final+Message("commentary","Trailing note")+end,"Trailing note");
            check(Phase(trailing)=="commentary"&&(bool)trailing["final_answer_observed"],"trailing commentary is distinguished from a different final in the same turn");
            var partial=Analyze(start+Message("partial_answer",Answer)+end,Answer);
            var unknown=Analyze(start+Message(null,Answer)+end,Answer);
            check(Phase(partial)=="partial_answer"&&Phase(unknown)=="unknown","partial and unspecified phases are not promoted to final");
            var ambiguous=Analyze(start+final+Message("commentary",Answer)+end,Answer);
            check(Phase(ambiguous)=="ambiguous","identical text with conflicting phases cannot identify the notification phase");
            var adjacent=Analyze(Event("task_started","before")+final+Event("task_complete","before")+
                start+progress+end+Event("task_started","after")+final+Event("task_complete","after"),Answer);
            check(Phase(adjacent)=="unknown"&&!(bool)adjacent["final_answer_observed"],"neighboring turns cannot supply a final answer for the target");
            var clipped=Analyze(final+end,Answer);
            check(Phase(clipped)=="unknown"&&!(bool)clipped["turn_start_seen"]&&(bool)clipped["turn_complete_seen"],
                "a tail without a start or context marker does not guess message ownership");
            var context=Analyze(Row("turn_context",new{turn_id="target"})+final+end,Answer);
            check(Phase(context)=="final_answer"&&!(bool)context["turn_start_seen"],"context can establish ownership without claiming the full turn was read");
            var damaged=Analyze(start+"not JSON\n"+final+end,Answer);
            check(Phase(damaged)=="unknown"&&(int)damaged["malformed_records"]==1,"malformed records break attribution rather than leaking across boundaries");
            var compacted=Analyze(start+Row("compacted",new {message="PRIVATE_COMPACTION",replacement_history=new[]{new{type="message",role="assistant",phase="final_answer"}}})+
                Row("event_msg",new {type="context_compacted"})+Message("commentary",Answer)+end,Answer);
            check((int)compacted["compacted_records"]==1&&(int)compacted["context_compacted_events"]==1&&
                !(bool)compacted["final_answer_observed"],"compaction is evidence, not a new final from replacement history");
            var aborted=Analyze(start+Event("turn_aborted","target"),null);
            check(NotificationFilter.TurnSuppressionReason(aborted)=="turn-aborted","aborted turns do not notify");
            check(NotificationFilter.TurnSuppressionReason(commentary)=="turn-commentary"&&
                NotificationFilter.TurnSuppressionReason(trailing)=="turn-commentary"&&
                NotificationFilter.TurnSuppressionReason(partial)=="turn-partial-answer",
                "only the notified message determines the phase even when the turn also has a final");
            check(NotificationFilter.TurnSuppressionReason(complete)==null&&
                NotificationFilter.TurnSuppressionReason(unknown)==null&&
                NotificationFilter.TurnSuppressionReason(ambiguous)==null&&
                NotificationFilter.TurnSuppressionReason(clipped)==null,
                "an unknown, ambiguous or out-of-window phase cannot veto a final");
            check(NotificationFilter.TurnSuppressionReason(Analyze(start+progress,null))==null&&
                NotificationFilter.TurnSuppressionReason(Analyze(start+progress+end,null))=="turn-commentary"&&
                NotificationFilter.TurnSuppressionReason(Analyze(start+progress+end,Answer))==null&&
                NotificationFilter.TurnSuppressionReason(Analyze(start+progress+final+end,null))==null,
                "an omitted message can use completed turn evidence without guessing during a flush");
            check(NotificationFilter.TurnSuppressionReason(Analyze(start+
                Row("event_msg",new {type="agent_message",phase="partial_answer",message=Answer}),Answer))=="turn-partial-answer",
                "the event stream can identify an intermediate notification before completion");
            check(NotificationFilter.TurnSuppressionReason(Analyze(Event("task_started","before")+Message("commentary",Answer)+
                Event("task_complete","before")+start+final+end,Answer))==null,
                "another turn's progress cannot suppress the target final");

            string recap=Json(new {summary="PRIVATE_RECAP",next_action=(string)null});
            var payload=NotificationEvidence.Parse(Notify(recap));
            payload["input-messages"]=new[]{NotificationEvidence.RecapPrefix+"\n\nConversation:\nPRIVATE_HISTORY"};
            var hint=NotificationEvidence.Describe(payload);
            check((bool)hint["codex_recap_prompt_match"]&&(bool)hint["recap_output_shape"]&&
                (string)hint["source_hint"]=="codex-recap-prompt-and-output","known recap request and JSON shape are recorded as separate hints");
            payload["input-messages"]=new[]{"Please return summary and next_action"};
            check((string)NotificationEvidence.Describe(payload)["source_hint"]=="recap-shaped-output-only",
                "user JSON requests are not labeled as Codex recap requests");
            payload["last-assistant-message"]="## Recap\nPRIVATE_CONTENT";
            check((bool)NotificationEvidence.Describe(payload)["recap_heading_hint"]&&
                !(bool)NotificationEvidence.Describe(payload)["recap_output_shape"],"recap headings alone are only a hint");
            payload["last-assistant-message"]="{\"summary\":\"a\",\"next_action\":false}";
            check(!(bool)NotificationEvidence.Describe(payload)["recap_output_shape"],"wrong recap value types are not a shape match");
            check(CompletionEvent.Key(Notify(Answer))==CompletionEvent.Key(Notify(recap)),"diagnostic hints do not change notification identity or filtering");

            string root=Path.Combine(Path.GetTempPath(),"codux-duck-turn-evidence-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Task observationTask=null;
            try {
                var observer=new TurnEvidence(root,Notify(Answer));
                check((string)observer.Capture()["status"]=="not-found","missing and ephemeral rollout records report unknown, not no final");
                check(NotificationFilter.TurnSuppressionReason(observer.BeforeDisplay())==null,
                    "missing rollouts keep the legacy notification behavior");
                string folder=Path.Combine(root,"sessions","2026","12","07");Directory.CreateDirectory(folder);
                string file=Path.Combine(folder,"rollout-test-"+ThreadId+".jsonl");
                string child=Row("session_meta",new {id=ThreadId,source=new {subagent=new {thread_spawn=new {parent_thread_id="parent"}}}});
                string user=Row("session_meta",new {id=ThreadId,source="vscode",thread_source="user",forked_from_id="parent"});
                File.WriteAllText(file,child+new string('x',TurnEvidence.MaxBytes+100)+"\n"+start+final+end,new UTF8Encoding(false));
                check(NotificationFilter.TurnSuppressionReason(observer.BeforeDisplay())=="session-subagent",
                    "a subagent's final stays silent even when the header is outside the tail window");
                File.WriteAllText(file,Row("session_meta",new {id=ThreadId,thread_source="subagent"})+start+final+end,Encoding.UTF8);
                check(NotificationFilter.TurnSuppressionReason(observer.BeforeDisplay())=="session-subagent",
                    "a matching thread source is sufficient, including with a UTF-8 BOM");
                File.WriteAllText(file,Row("session_meta",new {id=ThreadId,source=new {@internal="guardian"}})+
                    start+final+end,new UTF8Encoding(false));
                check(NotificationFilter.TurnSuppressionReason(observer.BeforeDisplay())=="session-internal",
                    "internal work does not create a duck");
                File.WriteAllText(file,child.Replace(ThreadId,Guid.NewGuid().ToString("D"))+start+final+end,new UTF8Encoding(false));
                check(NotificationFilter.TurnSuppressionReason(observer.BeforeDisplay())==null,
                    "mismatched session metadata cannot suppress the notified thread");
                File.WriteAllText(file,user+child+start+progress+final+end,new UTF8Encoding(false));
                check(NotificationFilter.TurnSuppressionReason(observer.BeforeDisplay())==null,
                    "a user fork can notify and later session records cannot override the header");
                File.WriteAllText(file,user+start,new UTF8Encoding(false));
                var writer=Task.Factory.StartNew(delegate {
                    Thread.Sleep(40);
                    File.AppendAllText(file,Message("commentary",Answer),new UTF8Encoding(false));
                });
                var flushed=observer.BeforeDisplay();writer.Wait();
                check(NotificationFilter.TurnSuppressionReason(flushed)=="turn-commentary",
                    "one bounded retry catches progress flushed shortly after notify");
                File.WriteAllText(file,start+final+end,new UTF8Encoding(false));
                check(Phase(observer.Capture())=="final_answer","real file lookup finds the exact thread and reads a complete bounded snapshot");
                File.WriteAllText(file,new string('x',TurnEvidence.MaxBytes+100)+"\n"+start+final+end+"{\"incomplete\":",new UTF8Encoding(false));
                var bounded=observer.Capture();
                check((bool)bounded["window_truncated"]&&(bool)bounded["incomplete_last_line"]&&
                    (int)bounded["read_bytes"]==TurnEvidence.MaxBytes&&Phase(bounded)=="final_answer",
                    "bounded UTF-8 tail skips partial first and unfinished last records");
                string archived=Path.Combine(root,"archived_sessions");Directory.CreateDirectory(archived);
                string moved=Path.Combine(archived,Path.GetFileName(file));File.Move(file,moved);
                check((string)observer.Capture()["status"]=="file-unavailable"&&Phase(observer.Capture())=="final_answer",
                    "moved sessions invalidate the cached path and can be found in archives");

                var diagnostics=new LaunchDiagnostics(root,"notify",Notify(Answer));
                diagnostics.Record("shown","window-shown");
                var worker=new Thread(()=>diagnostics.AddEvidence(complete,false));worker.Start();
                diagnostics.Record("closed","second-left-click");worker.Join();
                diagnostics.AddEvidence(compacted,true);
                string raw=File.ReadAllText(diagnostics.FilePath);
                var saved=NotificationEvidence.Parse(raw);
                check((string)saved["phase"]=="closed"&&(string)saved["reason"]=="second-left-click"&&
                    (string)NotificationEvidence.Object(saved,"turn_evidence")["status"]=="finished",
                    "concurrent evidence writes preserve dismissal and produce complete JSON");
                check((int)saved["schema"]==2&&NotificationEvidence.Text(saved,"duck_version")!=null,
                    "diagnostics identify their schema and installed duck version");
                foreach(string privateValue in new[]{Answer,"PRIVATE_PROMPT_SENTINEL","PRIVATE_DIRECTORY","PRIVATE_COMPACTION",ThreadId,"Working on it"})
                    check(!raw.Contains(privateValue),"diagnostics exclude raw content and identities: "+privateValue.Split(' ')[0]);
                check(!Json(hint).Contains("PRIVATE_RECAP")&&!Json(hint).Contains("PRIVATE_HISTORY"),"recap hints do not retain input or output values");

                // The second asynchronous observation sees a completion flushed after notification.
                File.WriteAllText(moved,start+Message("commentary",Answer),new UTF8Encoding(false));
                var asynchronous=new LaunchDiagnostics(root,"notify",Notify(Answer));
                asynchronous.Record("closed","test-closed");
                var delayed=new TurnEvidence(root,Notify(Answer));
                observationTask=delayed.Start(asynchronous,delayed.BeforeDisplay());
                bool first=false,finished=false;var clock=System.Diagnostics.Stopwatch.StartNew();
                while(clock.ElapsedMilliseconds<6000) {
                    Dictionary<string,object> current;
                    // Windows may briefly deny an open while File.Replace commits.
                    // Retry within the existing deadline; a permanent failure still fails the check.
                    try{current=NotificationEvidence.Parse(ReadShared(asynchronous.FilePath));}
                    catch(IOException){Thread.Sleep(20);continue;}
                    var evidence=NotificationEvidence.Object(current,"turn_evidence");
                    if(!first&&NotificationEvidence.Items(evidence,"observations").Cast<object>().Any()) {
                        first=true;File.AppendAllText(moved,end,new UTF8Encoding(false));
                    }
                    if(NotificationEvidence.Text(evidence,"status")=="finished") {
                        var snapshots=NotificationEvidence.Items(evidence,"observations").Cast<Dictionary<string,object>>().ToArray();
                        finished=snapshots.Length==2&&!(bool)snapshots[0]["turn_complete_seen"]&&(bool)snapshots[1]["turn_complete_seen"]&&
                            NotificationEvidence.Text(current,"phase")=="closed";break;
                    }
                    Thread.Sleep(20);
                }
                check(first&&finished,"second observation captures delayed flush without reopening or delaying the duck window");
            }finally {
                if(observationTask!=null)observationTask.Wait();
                string temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
                if(Path.GetFullPath(root).StartsWith(temp,StringComparison.OrdinalIgnoreCase))Directory.Delete(root,true);
            }
        }
    }
}
