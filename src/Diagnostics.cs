using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace CoduxDuck {
    // Capture only this process's ancestor names/PIDs, not command lines or the process inventory.
    static class ParentProcesses {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Entry {
            public uint Size,Usage,Id;public UIntPtr Heap;public uint Module,Threads,Parent;
            public int Priority;public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string Name;
        }
        [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint pid);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]static extern bool Process32FirstW(IntPtr snapshot,ref Entry entry);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]static extern bool Process32NextW(IntPtr snapshot,ref Entry entry);
        [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
        public static Dictionary<string,object> Capture() {
            var ancestors=new List<object>();
            var result=new Dictionary<string,object>{{"ancestors",ancestors},{"status","unavailable"}};
            IntPtr snapshot=CreateToolhelp32Snapshot(2,0);
            if(snapshot==new IntPtr(-1)){result["windows_error"]=Marshal.GetLastWin32Error();return result;}
            try {
                var table=new Dictionary<uint,Entry>();var entry=new Entry{Size=(uint)Marshal.SizeOf(typeof(Entry))};
                if(!Process32FirstW(snapshot,ref entry)){result["windows_error"]=Marshal.GetLastWin32Error();return result;}
                do{table[entry.Id]=entry;}while(Process32NextW(snapshot,ref entry));
                uint current;using(var self=Process.GetCurrentProcess())current=(uint)self.Id;
                Entry child;
                if(!table.TryGetValue(current,out child))return result;
                var visited=new HashSet<uint>{current};
                for(int i=0;i<6&&child.Parent!=0&&visited.Add(child.Parent);i++) {
                    Entry parent;
                    if(!table.TryGetValue(child.Parent,out parent)) {
                        ancestors.Add(new {pid=child.Parent,name=(string)null,status="exited-or-unavailable"});break;
                    }
                    ancestors.Add(new {pid=parent.Id,name=parent.Name,status="snapshot"});child=parent;
                }
                result["status"]="captured";return result;
            }finally{CloseHandle(snapshot);}
        }
    }

    // One bounded, atomically replaced record per invocation. Never store payloads or titles.
    sealed class LaunchDiagnostics {
        readonly string file;
        readonly object sync=new object();
        readonly Dictionary<string,object> data=new Dictionary<string,object>();
        readonly List<object> history=new List<object>();
        readonly List<object> observations=new List<object>();
        public string FilePath {get{return file;}}
        public LaunchDiagnostics(string stateDirectory,string source,string payload) {
            try {
                string directory=Path.Combine(stateDirectory,"diagnostics");Directory.CreateDirectory(directory);
                DateTime now=DateTime.UtcNow;string id=Guid.NewGuid().ToString("N");
                file=Path.Combine(directory,now.ToString("yyyyMMddTHHmmssfffZ")+"-"+id+".json");
                data["schema"]=2;data["launch_id"]=id;data["received_utc"]=now.ToString("o");
                data["duck_version"]=typeof(LaunchDiagnostics).Assembly.GetName().Version.ToString();
                data["source"]=source;data["history"]=history;
                using(var process=Process.GetCurrentProcess())data["pid"]=process.Id;
                data["process_origin"]=ParentProcesses.Capture();
                string executable=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"CoduxDuck.exe");
                using(var stream=File.OpenRead(executable))using(var hash=SHA256.Create())
                    data["binary_sha256"]=BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
                if(payload!=null)ReadMetadata(payload);
                Record("received",source);
            }catch(Exception error){Program.Log(stateDirectory,new IOException("Duck diagnostic initialization failed: "+error.GetType().Name));}
        }
        void ReadMetadata(string json) {
            data["payload_bytes"]=Encoding.UTF8.GetByteCount(json);
            data["event_key"]=CompletionEvent.Key(json);
            Dictionary<string,object> payload;
            try{payload=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);}
            catch(ArgumentException){data["payload_valid"]=false;return;}catch(InvalidOperationException){data["payload_valid"]=false;return;}
            data["payload_valid"]=payload!=null;if(payload==null)return;
            object value;
            foreach(string key in new string[]{"type","client"}) {
                if(payload.TryGetValue(key,out value)) {
                    string text=value as string;
                    data[key]=text!=null&&Regex.IsMatch(text,@"\A[A-Za-z0-9_. /-]{1,80}\z")?text:"unrecognized";
                }
            }
            foreach(string key in new string[]{"thread-id","turn-id","cwd"})
                if(payload.TryGetValue(key,out value)&&value is string)data[key+"_hash"]=CompletionEvent.Hash((string)value);
            if(payload.TryGetValue("input-messages",out value)) {
                var list=value as ICollection;data["input_message_count"]=list==null?(int?)null:list.Count;
            }
            data["has_assistant_message"]=payload.TryGetValue("last-assistant-message",out value)&&!String.IsNullOrEmpty(value as string);
            data["notification_evidence"]=NotificationEvidence.Describe(payload);
        }
        public void Record(string phase,string reason) {
            lock(sync) {
                string now=DateTime.UtcNow.ToString("o");
                data["phase"]=phase;data["reason"]=reason;
                if(history.Count<16)history.Add(new {at_utc=now,phase,reason});
                Write();
            }
        }
        public void SetEvidencePending() {
            lock(sync) {
                data["turn_evidence"]=new {status="pending",observations};Write();
            }
        }
        public void AddEvidence(Dictionary<string,object> snapshot,bool complete) {
            lock(sync) {
                if(observations.Count>=2)return;
                observations.Add(snapshot);
                data["turn_evidence"]=new {status=complete?"finished":"awaiting-second-observation",observations};
                Write(); // Keep the lifecycle phase/reason, including an already closed window.
            }
        }
        void Write() {
            if(file==null)return;
            string temporary=file+".tmp";
            try {
                data["updated_utc"]=DateTime.UtcNow.ToString("o");
                File.WriteAllText(temporary,new JavaScriptSerializer().Serialize(data),new UTF8Encoding(false));
                if(File.Exists(file))File.Replace(temporary,file,null);else File.Move(temporary,file);
                Prune(Path.GetDirectoryName(file));
            }catch(IOException){}catch(UnauthorizedAccessException){}
            finally{try{if(File.Exists(temporary))File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        public void SetEventKey(string key){lock(sync)data["event_key"]=key;}
        internal static void Prune(string directory) {
            var files=new DirectoryInfo(directory).GetFiles("*.json")
                .Where(f=>Regex.IsMatch(f.Name,@"\A[0-9]{8}T[0-9]{9}Z-[0-9a-f]{32}\.json\z"))
                .OrderByDescending(f=>f.LastWriteTimeUtc).ToArray();
            for(int i=0;i<files.Length;i++)if(i>=256||files[i].LastWriteTimeUtc<DateTime.UtcNow.AddDays(-30)) {
                try{files[i].Delete();}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }

    static class DiagnosticTests {
        public static void Run(Action<bool,string> check) {
            string root=Path.Combine(Path.GetTempPath(),"codux-duck-diagnostics-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                var first=new LaunchDiagnostics(root,"manual",null);
                first.SetEventKey(new string('a',64));first.Record("shown","window-shown");
                var second=new LaunchDiagnostics(root,"notify","{invalid private payload");
                second.Record("suppressed","unsupported-or-invalid-event");
                var parser=new JavaScriptSerializer();
                var one=parser.Deserialize<Dictionary<string,object>>(File.ReadAllText(first.FilePath));
                var two=parser.Deserialize<Dictionary<string,object>>(File.ReadAllText(second.FilePath));
                check(first.FilePath!=second.FilePath&&(string)one["phase"]=="shown"&&(string)two["phase"]=="suppressed",
                    "independent invocations keep separate diagnostic lifecycles");
                check((string)one["source"]=="manual"&&(bool)two["payload_valid"]==false&&
                    !File.ReadAllText(second.FilePath).Contains("private payload"),"manual and invalid launches are distinguishable without storing content");
                string folder=Path.Combine(root,"diagnostics");
                for(int i=0;i<260;i++)File.WriteAllText(Path.Combine(folder,"20261204T000000000Z-"+Guid.NewGuid().ToString("N")+".json"),"{}");
                string old=Path.Combine(folder,"20261204T000000000Z-"+Guid.NewGuid().ToString("N")+".json");
                File.WriteAllText(old,"{}");File.SetLastWriteTimeUtc(old,DateTime.UtcNow.AddDays(-31));
                string unrelated=Path.Combine(folder,"keep.json");File.WriteAllText(unrelated,"{}");
                LaunchDiagnostics.Prune(folder);
                check(Directory.GetFiles(folder,"*.json").Length==257&&!File.Exists(old)&&File.Exists(unrelated),
                    "diagnostic retention keeps at most 256 own records and preserves unrelated files");
            }finally {
                if(Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))Directory.Delete(root,true);
            }
        }
    }
}
