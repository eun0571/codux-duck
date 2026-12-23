using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace CoduxDuck {
    public sealed class MonitorArea {
        public string Name;
        public Rectangle Work;
        public MonitorArea(string name, Rectangle work) { Name=name; Work=work; }
        public double Floor { get { return Work.Bottom-8; } }
        public double CenterX { get { return Work.Left+Work.Width/2.0; } }
    }

    public sealed class DuckMotion {
        public List<MonitorArea> Monitors;
        public string State="hidden";
        public double X,Y,Since,Velocity,Speed=66,BaseY,AudioSeconds=2.716735,AudioElapsed;
        public double FromX,FromY,ToX,ToY,DismissY;
        public int Direction=1,Monitor,Next=-1,Jumps,Turns,AudioStarts,Frame;
        public bool InitialLanding,Mirror,BeginAudio,StopAudio,Finished;
        public double Opacity=1;
        public readonly List<string> History=new List<string>();
        public event Action<string> Changed;
        public DuckMotion(List<MonitorArea> monitors) { Monitors=monitors; }
        public static double Clamp(double v,double a,double b) { return Math.Max(a,Math.Min(b,v)); }
        public double Edge(int i,int direction) { var r=Monitors[i].Work; return direction>0?r.Right-72:r.Left+72; }
        public int Nearest(Point cursor) {
            int best=0; double cost=Double.PositiveInfinity;
            for(int i=0;i<Monitors.Count;i++) {
                Rectangle r=Monitors[i].Work;
                if(r.Contains(cursor)) return i;
                double dx=cursor.X-Clamp(cursor.X,r.Left,r.Right),dy=cursor.Y-Clamp(cursor.Y,r.Top,r.Bottom);
                double d=dx*dx+dy*dy;
                if(d<cost) { cost=d; best=i; }
            }
            return best;
        }
        public int Neighbor(int current,int direction) {
            int best=-1; double cost=Double.PositiveInfinity; var a=Monitors[current];
            for(int i=0;i<Monitors.Count;i++) {
                var b=Monitors[i];
                if(i==current || (b.CenterX-a.CenterX)*direction<=0) continue;
                double gap=direction>0?b.Work.Left-a.Work.Right:a.Work.Left-b.Work.Right;
                double vertical=Math.Max(0,Math.Max(b.Work.Top-a.Work.Bottom,a.Work.Top-b.Work.Bottom));
                double d=Math.Max(0,gap)+vertical*2+Math.Abs(b.Floor-a.Floor)*.25;
                if(d<cost) { cost=d; best=i; }
            }
            return best;
        }
        public void SetState(string value,double now) {
            State=value; Since=now; History.Add(value);
            if(Changed!=null) Changed(value);
        }
        public void Spawn(Point cursor,double now) {
            Jumps=Turns=AudioStarts=0; BeginAudio=false; StopAudio=true; Finished=false; History.Clear();
            Monitor=Nearest(cursor); var m=Monitors[Monitor];
            Direction=Neighbor(Monitor,1)>=0?1:Neighbor(Monitor,-1)>=0?-1:cursor.X<m.CenterX?1:-1;
            X=Clamp(cursor.X+(m.Work.Right-72-cursor.X>=72?72:-72),m.Work.Left+72,m.Work.Right-72);
            Y=Clamp(cursor.Y+36,m.Work.Top+122,m.Floor-70); BaseY=Y; Velocity=0; Speed=66;
            InitialLanding=true; SetState("hover",now); SelectFrame(now);
        }
        public void WalkDemo(int monitor,int direction,double now) {
            Jumps=Turns=AudioStarts=0; BeginAudio=false; StopAudio=true; Finished=false; History.Clear();
            Monitor=monitor; Direction=direction; X=Edge(monitor,direction)-direction*90;
            Y=Monitors[monitor].Floor; Speed=66; InitialLanding=false; SetState("walking",now);
        }
        public void Dismiss(double now) {
            if(State=="hidden"||State=="dismissing")return;
            StopAudio=true; BeginAudio=false; DismissY=Y; SetState("dismissing",now);
        }
        void Land(bool initial,double now) { InitialLanding=initial;Y=Monitors[Monitor].Floor;SetState("landing",now); }
        void BeginJump(double now) {
            var target=Monitors[Next];FromX=X;FromY=Y;
            ToX=Direction>0?target.Work.Left+80:target.Work.Right-80;ToY=target.Floor;
            SetState("jumping",now);
        }
        void UpdateJump(double now) {
            double u=Clamp((now-Since)/.72,0,1);
            // Rise enough to clear both floors even with large height differences.
            double height=Math.Max(110,Math.Abs(ToY-FromY)*.55+55);
            X=FromX+(ToX-FromX)*u;Y=FromY+(ToY-FromY)*u-4*height*u*(1-u);
            if(u>=1){Monitor=Next;Next=-1;Jumps++;Land(false,now);}
        }
        public void Update(double now,double dt,double audioPosition,bool audioFinished) {
            dt=Clamp(dt,0,.05); double elapsed=now-Since; var m=Monitors[Monitor];
            switch(State) {
                case "hover":
                    Y=BaseY-Math.Sin(elapsed/.085)*2.2;
                    if(elapsed>=.42){Y=BaseY;Velocity=0;SetState("falling",now);} break;
                case "falling":
                    Velocity+=1150*dt;Y+=Velocity*dt;
                    if(Y>=m.Floor)Land(true,now); break;
                case "landing":
                    if(elapsed>=.15) {
                        if(InitialLanding){BeginAudio=true;AudioStarts++;AudioElapsed=0;SetState("quack",now);}
                        else {Speed=66;SetState("walking",now);}
                    } break;
                case "quack":
                    AudioElapsed=audioPosition>=0?audioPosition:elapsed;
                    if(AudioElapsed>=AudioSeconds||audioFinished){StopAudio=true;Speed=66;SetState("walking",now);} break;
                case "walking": case "running":
                    double edge=Edge(Monitor,Direction),distance=(edge-X)*Direction;
                    int neighbor=Neighbor(Monitor,Direction);
                    if(State=="walking"&&neighbor>=0&&distance<=145){Next=neighbor;SetState("running",now);}
                    if(State=="running")Speed=Math.Min(235,Speed+650*dt);
                    X+=Direction*Speed*dt;Y=m.Floor;
                    if((edge-X)*Direction<=0) {
                        double airborneSeconds=Math.Max(0,(X-edge)*Direction)/Speed;
                        X=edge;
                        if(neighbor>=0){
                            Next=neighbor;
                            // Preserve time past the edge so even the takeoff frame moves.
                            BeginJump(now-airborneSeconds);UpdateJump(now);
                        }else SetState("turning",now);
                    } break;
                case "jumping":
                    UpdateJump(now);break;
                case "turning":
                    if(elapsed>=.27){Direction*=-1;Turns++;Speed=66;SetState("walking",now);} break;
                case "dismissing":
                    Y=DismissY+10*Clamp(elapsed/.18,0,1);
                    if(elapsed>=.18){Finished=true;SetState("hidden",now);} break;
            }
            SelectFrame(now);
        }
        public void SelectFrame(double now) {
            double elapsed=now-Since; Mirror=false;
            switch(State) {
                case "hover":Frame=new int[]{17,18,19,18}[(int)(elapsed/.085)%4];Mirror=Direction>0;break;
                case "falling":Frame=20;Mirror=Direction>0;break;
                case "landing":Frame=21;Mirror=Direction>0;break;
                case "quack":Frame=0;Mirror=Direction>0;break;
                case "walking":Frame=(Direction>0?10:6)+(int)(elapsed/.12)%4;break;
                case "running":
                    // A brief moving anticipation pose, never a stationary wait at the edge.
                    Frame=(Edge(Monitor,Direction)-X)*Direction<=Speed*.06?26:22+(int)(elapsed/.065)%4;
                    Mirror=Direction>0;break;
                case "jumping":Frame=elapsed<.36?27:28;Mirror=Direction>0;break;
                case "turning":Frame=(Direction>0?new int[]{16,15,14}:new int[]{14,15,16})[Math.Min(2,(int)(elapsed/.09))];break;
                case "dismissing":Frame=elapsed<.11?5:3;Mirror=Direction>0;break;
                default:Frame=0;break;
            }
            Opacity=State=="hover"?Clamp(elapsed/.10,0,1):State=="dismissing"?Clamp(1-elapsed/.18,0,1):1;
        }
    }

    // PCM output uses the device sample position for the mouth timeline.
    sealed class WavePlayback : IDisposable {
        [StructLayout(LayoutKind.Sequential,Pack=2)] struct WaveFormat {
            public ushort Format,Channels;public uint SamplesPerSecond,BytesPerSecond;public ushort BlockAlign,BitsPerSample,ExtraSize;
        }
        [StructLayout(LayoutKind.Sequential)] struct WaveHeader {
            public IntPtr Data;public uint Length,Recorded;public UIntPtr User;public uint Flags,Loops;public IntPtr Next;public UIntPtr Reserved;
        }
        [StructLayout(LayoutKind.Explicit,Size=12)] struct MmTime {
            [FieldOffset(0)]public uint Type;[FieldOffset(4)]public uint Value;
        }
        [DllImport("winmm.dll")]static extern uint waveOutOpen(out IntPtr handle,uint device,ref WaveFormat format,IntPtr callback,IntPtr instance,uint flags);
        [DllImport("winmm.dll")]static extern uint waveOutPrepareHeader(IntPtr handle,IntPtr header,uint size);
        [DllImport("winmm.dll")]static extern uint waveOutWrite(IntPtr handle,IntPtr header,uint size);
        [DllImport("winmm.dll")]static extern uint waveOutGetPosition(IntPtr handle,ref MmTime time,uint size);
        [DllImport("winmm.dll")]static extern uint waveOutReset(IntPtr handle);
        [DllImport("winmm.dll")]static extern uint waveOutUnprepareHeader(IntPtr handle,IntPtr header,uint size);
        [DllImport("winmm.dll")]static extern uint waveOutClose(IntPtr handle);
        IntPtr handle,header,data;WaveFormat format;readonly byte[] pcm;bool prepared,started;
        public double Duration {get;private set;}
        public WavePlayback(string file) {
            using(var reader=new BinaryReader(File.OpenRead(file))) {
                if(new string(reader.ReadChars(4))!="RIFF")throw new InvalidDataException("Expected RIFF WAV");
                reader.ReadUInt32();if(new string(reader.ReadChars(4))!="WAVE")throw new InvalidDataException("Expected WAV");
                while(reader.BaseStream.Position+8<=reader.BaseStream.Length) {
                    string tag=new string(reader.ReadChars(4));uint length=reader.ReadUInt32();long end=reader.BaseStream.Position+length;
                    if(tag=="fmt ") {
                        format.Format=reader.ReadUInt16();format.Channels=reader.ReadUInt16();format.SamplesPerSecond=reader.ReadUInt32();
                        format.BytesPerSecond=reader.ReadUInt32();format.BlockAlign=reader.ReadUInt16();format.BitsPerSample=reader.ReadUInt16();
                    } else if(tag=="data") pcm=reader.ReadBytes(checked((int)length));
                    reader.BaseStream.Position=end+(length%2);
                }
            }
            if(format.Format!=1||pcm==null||format.BytesPerSecond==0)throw new InvalidDataException("Expected PCM WAV data");
            Duration=(double)pcm.Length/format.BytesPerSecond;
        }
        static void Check(uint code,string operation){if(code!=0)throw new InvalidOperationException(operation+" failed: "+code);}
        public void Play(bool mute) {
            Dispose();Check(waveOutOpen(out handle,0xFFFFFFFF,ref format,IntPtr.Zero,IntPtr.Zero,0),"waveOutOpen");
            data=Marshal.AllocHGlobal(pcm.Length);
            Marshal.Copy(mute?new byte[pcm.Length]:pcm,0,data,pcm.Length);
            var h=new WaveHeader{Data=data,Length=(uint)pcm.Length};
            header=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WaveHeader)));Marshal.StructureToPtr(h,header,false);
            Check(waveOutPrepareHeader(handle,header,(uint)Marshal.SizeOf(typeof(WaveHeader))),"waveOutPrepareHeader");prepared=true;
            Check(waveOutWrite(handle,header,(uint)Marshal.SizeOf(typeof(WaveHeader))),"waveOutWrite");started=true;
        }
        public double Position {
            get {
                if(!started)return -1;
                var time=new MmTime{Type=2};
                if(waveOutGetPosition(handle,ref time,12)!=0)return -1;
                if(time.Type==2)return (double)time.Value/format.SamplesPerSecond;
                if(time.Type==4)return (double)time.Value/format.BytesPerSecond;
                if(time.Type==1)return time.Value/1000.0;
                return -1;
            }
        }
        public bool Finished {get {return started&&(((WaveHeader)Marshal.PtrToStructure(header,typeof(WaveHeader))).Flags&1)!=0;}}
        public void Dispose() {
            started=false;
            if(handle!=IntPtr.Zero){waveOutReset(handle);if(prepared)waveOutUnprepareHeader(handle,header,(uint)Marshal.SizeOf(typeof(WaveHeader)));waveOutClose(handle);handle=IntPtr.Zero;}
            prepared=false;
            if(header!=IntPtr.Zero){Marshal.FreeHGlobal(header);header=IntPtr.Zero;}
            if(data!=IntPtr.Zero){Marshal.FreeHGlobal(data);data=IntPtr.Zero;}
        }
    }

    static class Native {
        [StructLayout(LayoutKind.Sequential)]public struct Point {public int X,Y;public Point(int x,int y){X=x;Y=y;}}
        [StructLayout(LayoutKind.Sequential)]public struct Size {public int Width,Height;public Size(int w,int h){Width=w;Height=h;}}
        [StructLayout(LayoutKind.Sequential)]public struct Rect {public int Left,Top,Right,Bottom;}
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]public struct MonitorInfo {
            public int Size;public Rect Monitor,Work;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;
        }
        [StructLayout(LayoutKind.Sequential,Pack=1)]public struct Blend {public byte Operation,Flags,Alpha,Format;}
        public delegate bool MonitorCallback(IntPtr monitor,IntPtr dc,ref Rect rect,IntPtr data);
        [DllImport("user32.dll")]public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")]public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll",SetLastError=true)]public static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")]public static extern bool EnumDisplayMonitors(IntPtr dc,IntPtr clip,MonitorCallback callback,IntPtr data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]public static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
        [DllImport("user32.dll")]public static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")]public static extern int ReleaseDC(IntPtr window,IntPtr dc);
        [DllImport("gdi32.dll")]public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")]public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")]public static extern IntPtr SelectObject(IntPtr dc,IntPtr value);
        [DllImport("gdi32.dll")]public static extern bool DeleteObject(IntPtr value);
        [DllImport("user32.dll",SetLastError=true)]public static extern bool UpdateLayeredWindow(IntPtr window,IntPtr dstDc,ref Point dst,ref Size size,IntPtr srcDc,ref Point src,int key,ref Blend blend,int flags);
        [DllImport("user32.dll",SetLastError=true)]public static extern bool SetWindowPos(IntPtr window,IntPtr insertAfter,int x,int y,int width,int height,uint flags);
        [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]public static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
        [DllImport("user32.dll",SetLastError=true)]public static extern bool GetWindowRect(IntPtr window,out Rect rect);
        [DllImport("user32.dll")]public static extern IntPtr GetForegroundWindow();
        public const int ExtendedStyle=-20;
        public const long TopmostStyle=0x00000008;
        // Keep geometry, keyboard focus, and the owner's stacking position unchanged.
        public const uint KeepWindowState=0x0001|0x0002|0x0010|0x0200;
        public static bool IsTopmost(IntPtr window) {return (GetWindowLongPtr(window,ExtendedStyle).ToInt64()&TopmostStyle)!=0;}
        public static bool RaiseWithoutActivation(IntPtr window) {
            return SetWindowPos(window,new IntPtr(-1),0,0,0,0,KeepWindowState);
        }
        public static List<MonitorArea> Monitors() {
            var list=new List<MonitorArea>();
            EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,delegate(IntPtr monitor,IntPtr dc,ref Rect rect,IntPtr data){
                var info=new MonitorInfo();info.Size=Marshal.SizeOf(info);
                if(GetMonitorInfo(monitor,ref info))list.Add(new MonitorArea(info.Device,Rectangle.FromLTRB(info.Work.Left,info.Work.Top,info.Work.Right,info.Work.Bottom)));
                return true;
            },IntPtr.Zero);
            if(list.Count==0)throw new InvalidOperationException("No interactive monitors available");
            return list;
        }
    }

    sealed class DuckWindow : Form {
        readonly string directory,traceFile;readonly bool silent;readonly double closeAfter;readonly bool demo;
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();readonly Stopwatch clock=Stopwatch.StartNew();
        readonly List<Bitmap> pictures=new List<Bitmap>();readonly List<Bitmap> mirrored=new List<Bitmap>();
        readonly JavaScriptSerializer serializer=new JavaScriptSerializer();readonly List<Dictionary<string,object>> timeline=new List<Dictionary<string,object>>();
        readonly List<object> trace=new List<object>();WavePlayback audio;DuckMotion motion;double previous;bool audioFailed;
        IntPtr screenDc,memoryDc;IntPtr foregroundAtStart,foregroundAtLastStackCheck;
        double nextStackCheck,nextStackRefresh;int topmostRefreshes,topmostFailures,lastTopmostError;
        bool topmostObserved;
        Native.Point spawnCursor;bool cursorReadSucceeded,foregroundAfterShowUnchanged,soundSuppressed;
        readonly string eventKey,soundScope;readonly int spawnSlot;readonly Action onShown;
        readonly SessionTitle sessionTitle;readonly DuckInteraction interaction=new DuckInteraction();
        SpeechBubble bubble;Bitmap titleFrame;BubblePlacement bubblePlacement;double titleShownAt;
        bool titleWasShown;
        AudioLease soundLease;
        int activationCount;string dismissReason="window-closed";
        public string DismissReason {get{return dismissReason;}}
        public DuckWindow(string root,bool mute,double seconds,bool jumpDemo,string tracePath,string key,int slot,string scope,Action shown,SessionTitle title) {
            directory=root;silent=mute;closeAfter=seconds;demo=jumpDemo;traceFile=tracePath;
            eventKey=key;spawnSlot=slot;soundScope=scope;onShown=shown;sessionTitle=title;
            Text="Codux Duck - "+key.Substring(0,8);FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;TopMost=true;
            StartPosition=FormStartPosition.Manual;AutoScaleMode=AutoScaleMode.None;ClientSize=new Size(128,128);
            foregroundAtStart=Native.GetForegroundWindow();
            LoadAssets();audio=new WavePlayback(Path.Combine(directory,"quack.wav"));
            motion=new DuckMotion(Native.Monitors());motion.AudioSeconds=audio.Duration;
            motion.Changed+=RecordState;
            timer.Interval=16;timer.Tick+=Tick;
            Activated+=(sender,args)=>{activationCount++;};
            SetStyle(ControlStyles.StandardDoubleClick,false);
            MouseDown+=(sender,args)=>HandleClick(args.Button);
            Shown+=(sender,args)=>{
                screenDc=Native.GetDC(IntPtr.Zero);memoryDc=Native.CreateCompatibleDC(screenDc);
                Spawn();foregroundAfterShowUnchanged=Native.GetForegroundWindow()==foregroundAtStart;
                if(onShown!=null)onShown();timer.Start();
                // Form.Show can still change native ordering after the Shown callback.
                BeginInvoke(new Action(()=>{if(!IsDisposed)KeepAboveWindows(clock.Elapsed.TotalSeconds,true);}));
            };
        }
        protected override bool ShowWithoutActivation {get{return true;}}
        protected override CreateParams CreateParams {
            get {var value=base.CreateParams;value.ExStyle|=0x80000|0x80|0x08000000|(int)Native.TopmostStyle;return value;}
        }
        protected override void WndProc(ref Message message) {
            if(message.Msg==0x21){message.Result=new IntPtr(3);return;}
            base.WndProc(ref message);
        }
        void LoadAssets() {
            var config=serializer.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(directory,"animation.json")));
            var completion=(Dictionary<string,object>)config["completion"];
            foreach(var item in (System.Collections.ArrayList)completion["timeline"])timeline.Add((Dictionary<string,object>)item);
            using(var atlas=new Bitmap(Path.Combine(directory,"spritesheet.png"))) {
                for(int i=0;i<29;i++) {
                    var bitmap=new Bitmap(128,128,PixelFormat.Format32bppPArgb);
                    using(var g=Graphics.FromImage(bitmap)) {
                        g.CompositingMode=CompositingMode.SourceCopy;g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
                        g.DrawImage(atlas,new Rectangle(0,0,128,128),new Rectangle(i%8*64,i/8*64,64,64),GraphicsUnit.Pixel);
                    }
                    pictures.Add(bitmap);var flip=(Bitmap)bitmap.Clone();flip.RotateFlip(RotateFlipType.RotateNoneFlipX);mirrored.Add(flip);
                }
            }
        }
        void Spawn() {
            if(audio==null)return;
            StopPlayback();audioFailed=false;Native.Point point;
            cursorReadSucceeded=Native.GetCursorPos(out point);
            if(!cursorReadSucceeded)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),"Cannot read the cursor on the interactive desktop.");
            spawnCursor=point;
            motion.Monitors=Native.Monitors();double now=clock.Elapsed.TotalSeconds;
            if(demo)motion.WalkDemo(motion.Nearest(new Point(point.X,point.Y)),1,now);
            else {
                motion.Spawn(new Point(point.X,point.Y),now);
                var area=motion.Monitors[motion.Monitor];
                motion.X=DuckMotion.Clamp(motion.X+motion.Direction*(spawnSlot%4)*48,area.Work.Left+72,area.Work.Right-72);
                motion.Y=DuckMotion.Clamp(motion.Y-(spawnSlot/4)*48,area.Work.Top+122,area.Floor-70);
                motion.BaseY=motion.Y;
            }
            previous=now;Render();KeepAboveWindows(now,true);
        }
        void RecordState(string mode) {
            if(String.IsNullOrEmpty(traceFile))return;
            trace.Add(new {state=mode,time=clock.Elapsed.TotalSeconds,x=motion.X,y=motion.Y,monitor=motion.Monitor,jumps=motion.Jumps,turns=motion.Turns,audioStarts=motion.AudioStarts});
        }
        void StopPlayback() {
            if(audio!=null)audio.Dispose();
            if(soundLease!=null){soundLease.Dispose();soundLease=null;}
        }
        void HandleClick(MouseButtons button) {
            double now=clock.Elapsed.TotalSeconds;
            if(motion.State=="hidden"||motion.State=="dismissing")return;
            var action=interaction.Click(button);
            if(action==DuckClick.Ignore)return;
            StopPlayback();motion.BeginAudio=false;motion.StopAudio=false;previous=now;
            if(action==DuckClick.Dismiss) {
                dismissReason="second-left-click";motion.Dismiss(now);return;
            }
            titleWasShown=true;titleShownAt=now;
            motion.Frame=0;motion.Mirror=motion.Direction>0;motion.Opacity=1;
            SetTitle(sessionTitle.Fallback);
            // Index reads never block the UI; a second click can dismiss immediately.
            ThreadPool.QueueUserWorkItem(delegate {
                string title=sessionTitle.Resolve();
                try {
                    BeginInvoke(new Action(()=>{
                        if(!IsDisposed&&interaction.ShowingTitle)SetTitle(title);
                    }));
                }catch(InvalidOperationException){} // The duck may already have been dismissed.
            });
        }
        Rectangle SpriteBounds() {return new Rectangle((int)Math.Round(motion.X-64),(int)Math.Round(motion.Y-120),128,128);}
        void SetTitle(string title) {
            if(bubble!=null)bubble.Dispose();
            if(titleFrame!=null){titleFrame.Dispose();titleFrame=null;}
            var sprite=SpriteBounds();
            int monitor=motion.Nearest(new Point(sprite.Left+64,sprite.Top+64));
            var work=motion.Monitors[monitor].Work;
            bubble=new SpeechBubble(title,work.Width);bubblePlacement=bubble.Place(sprite,work);
            Render();
        }
        void KeepAboveWindows(double now,bool force) {
            if(!force&&now<nextStackCheck)return;
            nextStackCheck=now+.2;
            var foreground=Native.GetForegroundWindow();
            topmostObserved=Native.IsTopmost(Handle);
            if(force||!topmostObserved||foreground!=foregroundAtLastStackCheck||now>=nextStackRefresh) {
                if(Native.RaiseWithoutActivation(Handle)) {
                    topmostRefreshes++;topmostObserved=Native.IsTopmost(Handle);
                }else {
                    topmostFailures++;lastTopmostError=Marshal.GetLastWin32Error();
                    if(topmostFailures==1)Program.Log(Path.GetDirectoryName(traceFile),
                        new System.ComponentModel.Win32Exception(lastTopmostError,"Cannot keep the duck above other windows."));
                }
                foregroundAtLastStackCheck=foreground;nextStackRefresh=now+1;
            }
        }
        void Tick(object sender,EventArgs args) {
            double now=clock.Elapsed.TotalSeconds;
            if(closeAfter>0&&now>=closeAfter&&motion.State!="dismissing"){
                dismissReason="timeout";interaction.Close();motion.Dismiss(now);
            }
            if(interaction.ShowingTitle){previous=now;Render();KeepAboveWindows(now,false);return;}
            motion.Update(now,now-previous,audioFailed?-1:audio.Position,!audioFailed&&audio.Finished);previous=now;
            if(motion.StopAudio){StopPlayback();motion.StopAudio=false;}
            if(motion.BeginAudio) {
                motion.BeginAudio=false;
                try{
                    if(!silent)soundLease=new AudioLease(soundScope);
                    soundSuppressed=!silent&&!soundLease.CanPlay;
                    audio.Play(silent||soundSuppressed);
                }catch(Exception error){audioFailed=true;StopPlayback();Program.Log(Path.GetDirectoryName(traceFile),error);}
            }
            if(motion.State=="quack") {
                double ms=motion.AudioElapsed*1000;
                foreach(var frame in timeline) {
                    int at=Convert.ToInt32(frame["atMs"]),duration=Convert.ToInt32(frame["durationMs"]);
                    if(ms>=at&&ms<at+duration){motion.Frame=Convert.ToInt32(frame["frame"]);break;}
                }
            }
            if(motion.Finished){Close();return;}
            Render();KeepAboveWindows(now,false);
        }
        void Render() {
            if(memoryDc==IntPtr.Zero)return;
            var bounds=SpriteBounds();Bitmap animated=null;
            var blend=new Native.Blend{Operation=0,Flags=0,Alpha=(byte)Math.Round(motion.Opacity*255),Format=1};
            var bitmap=motion.Mirror?mirrored[motion.Frame]:pictures[motion.Frame];
            if(interaction.ShowingTitle&&bubble!=null) {
                bounds=bubblePlacement.Bounds;
                double progress=(clock.Elapsed.TotalSeconds-titleShownAt)/.14;
                if(progress>=1) {
                    if(titleFrame==null)titleFrame=bubble.Compose(bitmap,bubblePlacement,1);
                    bitmap=titleFrame;
                }else {animated=bubble.Compose(bitmap,bubblePlacement,progress);bitmap=animated;}
            }
            var position=new Native.Point(bounds.Left,bounds.Top);
            var size=new Native.Size(bounds.Width,bounds.Height);var origin=new Native.Point(0,0);
            IntPtr hbitmap=bitmap.GetHbitmap(Color.FromArgb(0));IntPtr old=Native.SelectObject(memoryDc,hbitmap);
            try {
                if(!Native.UpdateLayeredWindow(Handle,screenDc,ref position,ref size,memoryDc,ref origin,0,ref blend,2))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }finally{Native.SelectObject(memoryDc,old);Native.DeleteObject(hbitmap);if(animated!=null)animated.Dispose();}
        }
        protected override void OnFormClosed(FormClosedEventArgs e) {
            timer.Stop();timer.Dispose();StopPlayback();
            if(!String.IsNullOrEmpty(traceFile)) {
                var result=new {eventKey,spawnSlot,soundSuppressed,events=trace,frames=pictures.Count,audioSeconds=audio.Duration,muted=silent,audioDeviceFailed=audioFailed,
                    monitors=motion.Monitors.Select(m=>new{name=m.Name,x=m.Work.X,y=m.Work.Y,width=m.Work.Width,height=m.Work.Height}).ToArray(),
                    cursorReadSucceeded,spawnCursor=new{x=spawnCursor.X,y=spawnCursor.Y},
                    topmostObserved,topmostRefreshes,topmostFailures,lastTopmostError,
                    foregroundAfterShowUnchanged,activationCount,dismissReason,titleWasShown,
                    foregroundUnchanged=Native.GetForegroundWindow()==foregroundAtStart,closed=true};
                File.WriteAllText(traceFile,serializer.Serialize(result),new UTF8Encoding(false));
            }
            foreach(var b in pictures)b.Dispose();foreach(var b in mirrored)b.Dispose();
            if(bubble!=null)bubble.Dispose();if(titleFrame!=null)titleFrame.Dispose();
            if(memoryDc!=IntPtr.Zero)Native.DeleteDC(memoryDc);if(screenDc!=IntPtr.Zero)Native.ReleaseDC(IntPtr.Zero,screenDc);
            base.OnFormClosed(e);
        }
    }

    static class Program {
        public static void Log(string directory,Exception error) {
            try{File.AppendAllText(Path.Combine(directory,"error.log"),DateTime.UtcNow.ToString("o")+" "+error+Environment.NewLine);}catch{}
        }
        static string Value(string[] args,string key,string fallback) {int i=Array.IndexOf(args,key);return i>=0&&i+1<args.Length?args[i+1]:fallback;}
        [STAThread]static int Main(string[] args) {
            string directory=AppDomain.CurrentDomain.BaseDirectory;
            string stateDirectory=directory;
            LaunchDiagnostics diagnostics=null;
            TurnEvidence evidence=null;
            Dictionary<string,object> initial=null;
            try {
                if(args.Length>=2&&args[0]=="--self-test-argv") {
                    File.WriteAllText(args[1],new JavaScriptSerializer().Serialize(args.Skip(2).ToArray()),new UTF8Encoding(false));return 0;
                }
                try{Native.SetProcessDpiAwarenessContext(new IntPtr(-4));}catch(EntryPointNotFoundException){Native.SetProcessDPIAware();}
                if(args.Contains("--self-test")){SelfTest.Run(directory);return 0;}
                // Each completion has its own process/window; repeat delivery of one turn is ignored.
                string key=CompletionEvent.Hash(Guid.NewGuid().ToString("N"));
                bool silent=args.Contains("--silent");
                var title=new SessionTitle(SessionTitle.DefaultHome(),null,null);
                if(args.Contains("--notify")) {
                    string settingsPath=Value(args,"--settings",null);
                    if(String.IsNullOrEmpty(settingsPath))throw new ArgumentException("--notify requires --settings");
                    var settings=NotifySettings.Load(settingsPath);stateDirectory=settings.StateDirectory;
                    Directory.CreateDirectory(stateDirectory);
                    string payload=args[args.Length-1];
                    diagnostics=new LaunchDiagnostics(stateDirectory,"notify",payload);
                    // Existing handlers receive the exact original payload, even for an ignored event.
                    try{
                        PreviousNotify.Forward(settings.Previous,payload);
                        diagnostics.Record("forwarded",settings.Previous.Length==0?"no-previous-handler":"previous-handler-started");
                    }catch(Exception error){diagnostics.Record("forward-failed",error.GetType().Name);Log(stateDirectory,error);}
                    if(!settings.Enabled){diagnostics.Record("suppressed","disabled");return 0;}
                    key=CompletionEvent.Key(payload);if(key==null){diagnostics.Record("suppressed","unsupported-or-invalid-event");return 0;}
                    string suppressed=NotificationFilter.SuppressionReason(payload);
                    if(suppressed!=null){diagnostics.Record("suppressed",suppressed);return 0;}
                    // A progress notification must not claim the final answer's event key.
                    evidence=new TurnEvidence(settings.CodexHome,payload);
                    initial=evidence.BeforeDisplay();
                    suppressed=NotificationFilter.TurnSuppressionReason(initial);
                    if(suppressed!=null) {
                        diagnostics.AddEvidence(initial,true);
                        diagnostics.Record("suppressed",suppressed);return 0;
                    }
                    silent=settings.Silent;
                    title=SessionTitle.FromPayload(payload,settings.CodexHome);
                }
                if(diagnostics==null)diagnostics=new LaunchDiagnostics(stateDirectory,"manual",null);
                diagnostics.SetEventKey(key);
                string scope=CompletionEvent.Scope(stateDirectory);
                using(var completion=new CompletionLease(Path.Combine(stateDirectory,"events"),key)) {
                    if(!completion.Accepted){diagnostics.Record("suppressed",completion.Decision);return 0;}
                    diagnostics.Record("accepted",completion.Decision);
                    Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                    double duration=Double.Parse(Value(args,"--close-after","0"),System.Globalization.CultureInfo.InvariantCulture);
                    string traces=Path.Combine(stateDirectory,"traces");Directory.CreateDirectory(traces);
                    foreach(var old in new DirectoryInfo(traces).GetFiles("*.json").OrderByDescending(f=>f.LastWriteTimeUtc).Skip(127)) {
                        if(old.Name.Length==69&&old.Name.Substring(0,64).All(Uri.IsHexDigit)) {
                            try{old.Delete();}catch(IOException){}catch(UnauthorizedAccessException){}
                        }
                    }
                    string tracePath=Value(args,"--trace",Path.Combine(traces,key+".json"));
                    using(var slot=new SpawnSlot(scope))
                    using(var form=new DuckWindow(directory,silent,duration,args.Contains("--jump-demo"),tracePath,key,slot.Index,scope,
                        ()=>{completion.MarkShown();diagnostics.Record("shown","window-shown");
                            if(evidence!=null)evidence.Start(diagnostics,initial);},title)) {
                        form.FormClosed+=(sender,eventArgs)=>diagnostics.Record("closed",form.DismissReason);
                        Application.Run(form);
                    }
                }
                return 0;
            }catch(Exception error){if(diagnostics!=null)diagnostics.Record("failed",error.GetType().Name);Log(stateDirectory,error);return 1;}
        }
    }

    static class SelfTest {
        static int checks;
        static void Check(bool condition,string text){checks++;if(!condition)throw new Exception("Self-test: "+text);}
        static void CheckWindowStacking() {
            // An unshown test window exercises the real Win32 flags without opening UI.
            using(var window=new Form()) {
                window.ShowInTaskbar=false;window.StartPosition=FormStartPosition.Manual;
                window.Bounds=new Rectangle(140,160,128,128);
                var handle=window.Handle;var foreground=Native.GetForegroundWindow();
                Native.Rect before,after;
                Check(Native.GetWindowRect(handle,out before),"read test window bounds");
                Check(Native.RaiseWithoutActivation(handle)&&Native.IsTopmost(handle),"topmost request sets the actual native style");
                Check(Native.GetWindowRect(handle,out after)&&before.Left==after.Left&&before.Top==after.Top&&
                    before.Right==after.Right&&before.Bottom==after.Bottom,"topmost refresh preserves sprite geometry");
                Check(Native.GetForegroundWindow()==foreground,"topmost refresh does not steal focus");
                Check(Native.SetWindowPos(handle,new IntPtr(-2),0,0,0,0,Native.KeepWindowState)&&!Native.IsTopmost(handle),
                    "simulate lost topmost state");
                Check(Native.RaiseWithoutActivation(handle)&&Native.IsTopmost(handle)&&Native.GetForegroundWindow()==foreground,
                    "recover lost topmost state without activation");
            }
        }
        static void CheckSeamlessTakeoff(List<MonitorArea> monitors,int monitor,int direction,double dt) {
            var motion=new DuckMotion(monitors);double now=0;
            motion.WalkDemo(monitor,direction,now);
            bool advanced=true,sawJump=false,sawMovingCrouch=false;
            int target=motion.Neighbor(monitor,direction);
            for(int i=0;i<600&&motion.Jumps==0;i++) {
                double before=motion.X;now+=dt;motion.Update(now,dt,-1,false);
                advanced&=(motion.X-before)*direction>0;
                sawJump|=motion.State=="jumping";
                sawMovingCrouch|=motion.State=="running"&&motion.Frame==26;
            }
            Check(advanced&&sawJump&&motion.Jumps==1&&motion.Monitor==target,
                "continuous run-to-jump motion in direction "+direction+" at dt "+dt);
            Check(sawMovingCrouch,"takeoff anticipation is shown while moving");
        }
        public static void Run(string directory) {
            checks=0;
            NotificationTests.Run(Check);
            DiagnosticTests.Run(Check);
            TurnEvidenceTests.Run(Check);
            SpeechBubbleTests.Run(directory,Check);
            CheckWindowStacking();
            using(var atlas=new Bitmap(Path.Combine(directory,"spritesheet.png"))) {
                Check(atlas.Width==512&&atlas.Height==256,"atlas dimensions match all 29 frames");
                Check(atlas.GetPixel(0,0).A==0,"sprite background is transparent");
            }
            var monitors=new List<MonitorArea>{new MonitorArea("left",new Rectangle(-1920,120,1920,1040)),new MonitorArea("right",new Rectangle(0,0,2560,1400))};
            var m=new DuckMotion(monitors);double now=0;m.Spawn(new Point(-600,400),now);
            Check(m.Monitor==0&&m.X==-528,"negative-coordinate cursor selection");
            Check(m.Neighbor(0,1)==1&&m.Neighbor(0,-1)==-1,"directional neighbors");
            bool startedBeforeLanding=false;
            for(int n=0;n<600;n++){now+=.016;m.Update(now,.016,-1,false);if(m.BeginAudio){startedBeforeLanding=m.History.IndexOf("landing")<0;m.BeginAudio=false;}}
            Check(!startedBeforeLanding&&m.AudioStarts==1,"one audio trigger after landing");
            Check(m.History.Contains("quack")&&m.History.Contains("walking"),"quack finishes then walks");
            m.WalkDemo(0,1,now);for(int n=0;n<220;n++){now+=.016;m.Update(now,.016,-1,false);}
            Check(m.Jumps==1&&m.Monitor==1&&Math.Abs(m.Y-monitors[1].Floor)<1,"jump to lower neighbor floor");
            Check(m.AudioStarts==0,"no quack after transfer");
            m.WalkDemo(1,-1,now);for(int n=0;n<220;n++){now+=.016;m.Update(now,.016,-1,false);}
            Check(m.Jumps==1&&m.Monitor==0&&Math.Abs(m.Y-monitors[0].Floor)<1,"jump to higher neighbor floor");
            m.WalkDemo(0,-1,now);var rear=new HashSet<int>();for(int n=0;n<150;n++){now+=.016;m.Update(now,.016,-1,false);if(m.State=="turning")rear.Add(m.Frame);}
            Check(m.Turns==1&&rear.SetEquals(new int[]{14,15,16}),"outer-edge turnaround");
            m.Dismiss(now);for(int n=0;n<20;n++){now+=.016;m.Update(now,.016,-1,false);}
            Check(m.Finished&&m.StopAudio,"dismiss stops audio and motion");
            using(var wave=new WavePlayback(Path.Combine(directory,"quack.wav")))Check(Math.Abs(wave.Duration-2.716735)<.001,"WAV duration");
            // Actual desktop layout: a portrait monitor to the left, with a lower floor.
            var desktop=new List<MonitorArea>{new MonitorArea("primary",new Rectangle(0,0,1920,1032)),
                new MonitorArea("portrait",new Rectangle(-1080,-407,1080,1872))};
            foreach(double dt in new double[]{1.0/120,1.0/60,1.0/30,.05}) {
                CheckSeamlessTakeoff(desktop,0,-1,dt);
                CheckSeamlessTakeoff(desktop,1,1,dt);
            }
            File.WriteAllText(Path.Combine(directory,"self-test.json"),new JavaScriptSerializer().Serialize(new{passed=true,checks=checks,frames=29}),new UTF8Encoding(false));
        }
    }
}
