using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace CoduxDuck {
    enum DuckClick { Ignore, ShowTitle, Dismiss }

    sealed class DuckInteraction {
        public bool ShowingTitle {get;private set;}
        public bool Dismissing {get;private set;}
        public DuckClick Click(MouseButtons button) {
            if(button!=MouseButtons.Left||Dismissing)return DuckClick.Ignore;
            if(!ShowingTitle){ShowingTitle=true;return DuckClick.ShowTitle;}
            Close();return DuckClick.Dismiss;
        }
        public void Close(){ShowingTitle=false;Dismissing=true;}
    }

    // Read only the name index, never conversation text or the state database.
    sealed class SessionTitle {
        readonly string home,thread;
        public readonly string Fallback;
        public SessionTitle(string codexHome,string threadId,string cwd) {
            home=codexHome;thread=threadId;
            string folder="Codux session";
            if(!String.IsNullOrWhiteSpace(cwd)) {
                try{folder=new DirectoryInfo(cwd).Name;}catch(ArgumentException){}catch(NotSupportedException){}catch(PathTooLongException){}
            }
            Fallback=String.IsNullOrEmpty(thread)?"Codux Duck":Clean(folder+" \u00b7 "+thread.Substring(0,Math.Min(8,thread.Length)));
        }
        public static string DefaultHome() {
            string value=Environment.GetEnvironmentVariable("CODEX_HOME");
            return String.IsNullOrWhiteSpace(value)?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex"):value;
        }
        public static SessionTitle FromPayload(string json,string home) {
            var data=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
            object thread,cwd;
            data.TryGetValue("thread-id",out thread);data.TryGetValue("cwd",out cwd);
            return new SessionTitle(home,thread as string,cwd as string);
        }
        public static string Clean(string text) {
            text=Regex.Replace(text??"",@"\s+"," ").Trim();
            var starts=StringInfo.ParseCombiningCharacters(text);
            return starts.Length>256?text.Substring(0,starts[256])+"\u2026":text;
        }
        public string Resolve() {
            if(String.IsNullOrEmpty(thread))return Fallback;
            try {
                var serializer=new JavaScriptSerializer();
                foreach(string line in ReverseLines(Path.Combine(home,"session_index.jsonl"))) {
                    Dictionary<string,object> record;
                    try{record=serializer.Deserialize<Dictionary<string,object>>(line);}
                    catch(ArgumentException){continue;}catch(InvalidOperationException){continue;}
                    object id,name;
                    if(record==null||!record.TryGetValue("id",out id)||!String.Equals(id as string,thread,StringComparison.Ordinal))continue;
                    string title=record.TryGetValue("thread_name",out name)?Clean(name as string):"";
                    return String.IsNullOrEmpty(title)?Fallback:title; // Latest matching entry wins.
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}catch(NotSupportedException){}
            return Fallback;
        }
        static IEnumerable<string> ReverseLines(string path) {
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                long end=file.Length;var buffer=new byte[8192];var line=new List<byte>();bool oversized=false;
                while(end>0) {
                    int count=(int)Math.Min(buffer.Length,end);end-=count;file.Position=end;
                    int read=0;while(read<count){int n=file.Read(buffer,read,count-read);if(n==0)yield break;read+=n;}
                    for(int i=count-1;i>=0;i--) {
                        if(buffer[i]==10) {
                            if(line.Count>0&&!oversized){line.Reverse();yield return Encoding.UTF8.GetString(line.ToArray()).Trim('\r','\uFEFF');}
                            line.Clear();oversized=false;
                        }else if(line.Count<65536)line.Add(buffer[i]);else oversized=true;
                    }
                }
                if(line.Count>0&&!oversized){line.Reverse();yield return Encoding.UTF8.GetString(line.ToArray()).Trim('\r','\uFEFF');}
            }
        }
    }

    sealed class SpeechBubble : IDisposable {
        const int Tail=12,Gap=4,PaddingX=16,PaddingY=10;
        readonly Font font;readonly StringFormat format;readonly string title;
        public readonly Size BodySize;
        public SpeechBubble(string text,int availableWidth) {
            title=SessionTitle.Clean(text);
            font=new Font("Malgun Gothic",16,FontStyle.Regular,GraphicsUnit.Pixel);
            format=new StringFormat {Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,
                Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.LineLimit};
            using(var image=new Bitmap(1,1))using(var g=Graphics.FromImage(image)) {
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                int maxWidth=Math.Max(64,Math.Min(360,availableWidth-16));
                int textWidth=maxWidth-PaddingX*2;
                var measured=g.MeasureString(title,font,textWidth,format);
                int width=Math.Min(maxWidth,Math.Max(112,(int)Math.Ceiling(measured.Width)+PaddingX*2));
                int height=(int)Math.Ceiling(Math.Min(font.GetHeight(g)*2,measured.Height))+PaddingY*2;
                BodySize=new Size(width,Math.Max(44,height));
            }
        }
        public BubblePlacement Place(Rectangle sprite,Rectangle work) {
            int width=BodySize.Width,height=BodySize.Height;
            int x=(int)DuckMotion.Clamp(sprite.Left+sprite.Width/2-width/2,work.Left+8,work.Right-width-8);
            bool below=sprite.Top-Gap-Tail-height<work.Top+8;
            int y=below?sprite.Bottom+Gap+Tail:sprite.Top-Gap-Tail-height;
            var body=new Rectangle(x,y,width,height);
            var bubble=new Rectangle(x,below?y-Tail:y,width,height+Tail);
            var bounds=Rectangle.Union(sprite,bubble);
            int tip=(int)DuckMotion.Clamp(sprite.Left+sprite.Width/2-x,18,width-18);
            return new BubblePlacement {Bounds=bounds,Body=body,Sprite=sprite,TailX=tip,Below=below};
        }
        public Bitmap Compose(Bitmap sprite,BubblePlacement place,double progress) {
            var bitmap=new Bitmap(place.Bounds.Width,place.Bounds.Height,PixelFormat.Format32bppPArgb);
            using(var g=Graphics.FromImage(bitmap)) {
                g.CompositingMode=CompositingMode.SourceOver;
                g.DrawImageUnscaled(sprite,place.Sprite.Left-place.Bounds.Left,place.Sprite.Top-place.Bounds.Top);
                double eased=1-Math.Pow(1-DuckMotion.Clamp(progress,0,1),3);
                using(var panel=new Bitmap(BodySize.Width,BodySize.Height+Tail,PixelFormat.Format32bppPArgb)) {
                    using(var pg=Graphics.FromImage(panel))Draw(pg,place);
                    // A small upward reveal, clipped to its final footprint. No sprite movement.
                    int dy=(int)Math.Round((1-eased)*6)*(place.Below?-1:1);
                    var matrix=new ColorMatrix();matrix.Matrix33=(float)eased;
                    using(var attributes=new ImageAttributes()) {
                        attributes.SetColorMatrix(matrix);
                        int py=place.Body.Top-place.Bounds.Top-(place.Below?Tail:0);
                        var target=new Rectangle(place.Body.Left-place.Bounds.Left,py+dy,panel.Width,panel.Height);
                        g.DrawImage(panel,target,0,0,panel.Width,panel.Height,GraphicsUnit.Pixel,attributes);
                    }
                }
            }
            return bitmap;
        }
        void Draw(Graphics g,BubblePlacement place) {
            int w=BodySize.Width,h=BodySize.Height,y=place.Below?Tail:0;
            g.SmoothingMode=SmoothingMode.None;g.PixelOffsetMode=PixelOffsetMode.Half;
            using(var outline=new SolidBrush(Color.FromArgb(76,65,58)))
            using(var fill=new SolidBrush(Color.FromArgb(255,248,234))) {
                PixelBox(g,outline,new Rectangle(0,y,w,h));
                PixelBox(g,fill,new Rectangle(2,y+2,w-4,h-4));
                // Stepped, integral-pixel tail; overlap the body to avoid a seam.
                for(int i=0;i<6;i++) {
                    int row=place.Below?y-2*(i+1):y+h-2+i*2;
                    int tw=16-i*2;
                    g.FillRectangle(outline,place.TailX-tw/2,row,tw,2);
                    if(tw>4)g.FillRectangle(fill,place.TailX-tw/2+2,row,tw-4,2);
                }
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                g.PixelOffsetMode=PixelOffsetMode.Default;
                g.DrawString(title,font,outline,new RectangleF(PaddingX,y+PaddingY,w-2*PaddingX,h-2*PaddingY),format);
            }
        }
        static void PixelBox(Graphics g,Brush brush,Rectangle r) {
            g.FillRectangle(brush,r.X+4,r.Y,r.Width-8,r.Height);
            g.FillRectangle(brush,r.X+2,r.Y+2,r.Width-4,r.Height-4);
            g.FillRectangle(brush,r.X,r.Y+4,r.Width,r.Height-8);
        }
        public void Dispose(){font.Dispose();format.Dispose();}
    }

    sealed class BubblePlacement {
        public Rectangle Bounds,Body,Sprite;public int TailX;public bool Below;
    }

    static class SpeechBubbleTests {
        public static void Run(string directory,Action<bool,string> check) {
            var interaction=new DuckInteraction();
            check(interaction.Click(MouseButtons.Right)==DuckClick.Ignore&&!interaction.ShowingTitle,
                "right-click does not reveal or dismiss the duck");
            check(interaction.Click(MouseButtons.Left)==DuckClick.ShowTitle&&interaction.ShowingTitle&&!interaction.Dismissing,
                "first left-click reveals the title and keeps the duck alive");
            check(interaction.Click(MouseButtons.Right)==DuckClick.Ignore&&interaction.ShowingTitle&&
                interaction.Click(MouseButtons.Middle)==DuckClick.Ignore,"other buttons do not consume the second left-click");
            check(interaction.Click(MouseButtons.Left)==DuckClick.Dismiss&&!interaction.ShowingTitle&&interaction.Dismissing,
                "second left-click dismisses the duck instead of toggling its title");
            check(interaction.Click(MouseButtons.Left)==DuckClick.Ignore,"dismissal cannot reopen the bubble");

            string root=Path.Combine(Path.GetTempPath(),"codux-duck-title-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                string title="\uC778\uC99D \uB85C\uC9C1 \uC810\uAC80";
                var source=SessionTitle.FromPayload("{\"thread-id\":\"thread-123456\",\"cwd\":\"C:/sample-project\"}",root);
                check(source.Resolve()=="sample-project \u00b7 thread-1","missing index has a useful fallback without reading sessions");
                string path=Path.Combine(root,"session_index.jsonl");
                var serializer=new JavaScriptSerializer();
                string old=serializer.Serialize(new {id="thread-123456",thread_name="Old title"});
                string recent=serializer.Serialize(new {id="thread-123456",thread_name=title});
                File.WriteAllText(path,old+"\n"+new string('x',8200)+"\n"+recent+"\n{incomplete",new UTF8Encoding(false));
                check(source.Resolve()==title,"latest Unicode title survives malformed records and reverse-read block boundaries");
                File.AppendAllText(path,"\n"+serializer.Serialize(new {id="other",thread_name="Another session"})+"\n");
                check(source.Resolve()==title,"another session's title is never substituted");
                using(var writer=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.ReadWrite)) {
                    byte[] update=Encoding.UTF8.GetBytes(serializer.Serialize(new {id="thread-123456",thread_name="Renamed session"}));
                    writer.Write(update,0,update.Length);writer.Flush();
                    check(source.Resolve()=="Renamed session","title changes are readable while the index is open for writing");
                }
                File.AppendAllText(path,"\n"+serializer.Serialize(new {id="thread-123456",thread_name=""})+"\n");
                check(source.Resolve()==source.Fallback,"a cleared latest name does not resurrect an old title");

                using(var atlas=new Bitmap(Path.Combine(directory,"spritesheet.png")))
                using(var sprite=new Bitmap(128,128,PixelFormat.Format32bppPArgb)) {
                    using(var g=Graphics.FromImage(sprite)) {
                        g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
                        g.DrawImage(atlas,new Rectangle(0,0,128,128),new Rectangle(0,0,64,64),GraphicsUnit.Pixel);
                    }
                    var work=new Rectangle(-1080,-407,1080,1872);
                    var spriteBounds=new Rectangle(-500,1200,128,128);
                    using(var bubble=new SpeechBubble(title,work.Width)) {
                        var place=bubble.Place(spriteBounds,work);
                        using(var frame=bubble.Compose(sprite,place,1)) {
                            bool same=true;int compared=0;
                            for(int y=0;y<128;y++)for(int x=0;x<128;x++) {
                                var original=sprite.GetPixel(x,y);if(original.A!=255)continue;
                                compared++;
                                same&=frame.GetPixel(x+spriteBounds.Left-place.Bounds.Left,y+spriteBounds.Top-place.Bounds.Top).ToArgb()==original.ToArgb();
                            }
                            check(same&&compared>100,"expanding the layered window preserves the duck's physical position and pixels");
                            check(frame.GetPixel(0,0).A==0,"stepped bubble corners leave the desktop transparent");
                            frame.Save(Path.Combine(directory,"speech-bubble-preview.png"),ImageFormat.Png);
                        }
                        using(var opening=bubble.Compose(sprite,place,0)) {
                            check(opening.GetPixel(place.Body.Left-place.Bounds.Left+20,place.Body.Top-place.Bounds.Top+20).A==0,
                                "the bubble animates in without hiding the duck");
                        }
                    }
                    string longTitle=String.Join(" ",new string[]{title,title,title,title,title,title,title,title,title,title});
                    using(var bubble=new SpeechBubble(longTitle,work.Width)) {
                        check(bubble.BodySize.Width<=360&&bubble.BodySize.Height<=70,"long titles stay within two bounded text lines");
                        foreach(int x in new int[]{work.Left,work.Right-128}) {
                            var place=bubble.Place(new Rectangle(x,1200,128,128),work);
                            check(place.Body.Left>=work.Left+8&&place.Body.Right<=work.Right-8,
                                "bubble stays readable at the monitor edge "+x);
                        }
                        var top=bubble.Place(new Rectangle(-700,work.Top+8,128,128),work);
                        check(top.Below&&top.Bounds.Top>=work.Top&&top.Bounds.Bottom<=work.Bottom,
                            "a duck near the top edge places its bubble below itself");
                        var placeLong=bubble.Place(spriteBounds,work);
                        using(var frame=bubble.Compose(sprite,placeLong,1))
                            frame.Save(Path.Combine(directory,"speech-bubble-long-preview.png"),ImageFormat.Png);
                    }
                }
            }finally {
                if(Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))Directory.Delete(root,true);
            }
        }
    }
}
