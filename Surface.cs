using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

sealed partial class Parcel {
    readonly ContextMenuStrip fileMenu = new ContextMenuStrip();
    readonly FlowLayoutPanel rows = new FlowLayoutPanel();
    readonly FlowLayoutPanel selection = new FlowLayoutPanel();
    readonly Dictionary<string, DownloadRow> displayed = new Dictionary<string, DownloadRow>();
    readonly HashSet<string> checkedJobs = new HashSet<string>();
    readonly ToolTip fileTips = new ToolTip();
    TextBox searchBox;
    string selectionAnchor;
    bool moving, settingsOpen;
    readonly Panel settingsPanel=new Panel();
    readonly Panel guide=new Panel();
    readonly Label guideText=new Label();
    FlowLayoutPanel guideActions;
    SoftButton updateNow;
    static readonly Font BoldFont=new Font("Segoe UI",10,FontStyle.Bold);
    static readonly Font GlyphFont=new Font("Segoe UI",14);
    readonly FlowLayoutPanel updateActions=new FlowLayoutPanel();
    bool searchWasVisible;

    void BuildSurface() {
        Size=new Size(710,515);
        MinimumSize=new Size(485,340);
        AutoScaleMode=AutoScaleMode.Dpi;
        Padding=new Padding(8);
        BackColor=Teal;

        var content=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Cream,ColumnCount=1,RowCount=4,Margin=Padding.Empty};
        content.RowStyles.Add(new RowStyle(SizeType.Absolute,68));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        Controls.Add(content);

        var masthead=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Peach,ColumnCount=2,Padding=new Padding(16,10,14,9),Margin=Padding.Empty};
        masthead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        masthead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var brand=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Anchor=AnchorStyles.Left,Margin=Padding.Empty};
        brand.Controls.Add(new PictureBox{Image=new Icon(Icon,32,32).ToBitmap(),SizeMode=PictureBoxSizeMode.Zoom,Size=new Size(32,32),Margin=new Padding(0,4,10,0)});
        brand.Controls.Add(new Label{Text="Parcel",AutoSize=true,Font=new Font(Font.FontFamily,19,FontStyle.Bold),Margin=Padding.Empty});
        masthead.Controls.Add(brand,0,0);
        var actions=new FlowLayoutPanel{AutoSize=true,Anchor=AnchorStyles.Right,WrapContents=false,Margin=Padding.Empty};
        actions.Controls.Add(ActionButton("Search",()=>{if(settingsOpen)Settings();searchBox.Visible=!searchBox.Visible;if(searchBox.Visible)searchBox.Focus();else searchBox.Clear();},Peach));
        actions.Controls.Add(ActionButton("Settings",Settings,Peach));
        actions.Controls.Add(ActionButton("+ Add",Add,Coral));
        masthead.Controls.Add(actions,1,0);
        content.Controls.Add(masthead,0,0);

        searchBox=new TextBox{Dock=DockStyle.Top,Margin=new Padding(18,9,18,4),AccessibleName="Search downloads",Visible=false};
        searchBox.TextChanged+=(sender,e)=>Draw();
        content.Controls.Add(searchBox,0,1);

        // The selection bar sits at the bottom so the list never moves when items are selected.
        selection.AutoSize=false;selection.Height=48;selection.Dock=DockStyle.Bottom;selection.Padding=new Padding(16,7,16,5);selection.Visible=false;
        selection.BackColor=ColorTranslator.FromHtml("#FFF3EA");

        rows.Dock=DockStyle.Fill;rows.Margin=Padding.Empty;rows.Padding=new Padding(15,8,15,9);
        rows.FlowDirection=FlowDirection.TopDown;rows.WrapContents=false;rows.AutoScroll=true;
        rows.SizeChanged+=(sender,e)=>SetRowWidths();
        var body=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
        body.Controls.Add(rows);
        settingsPanel.Dock=DockStyle.Fill;settingsPanel.Visible=false;
        body.Controls.Add(settingsPanel);
        // Setup strip: shows the one manual step (loading the extension) and helper download progress.
        guide.Dock=DockStyle.Top;guide.Height=104;guide.Visible=false;guide.BackColor=ColorTranslator.FromHtml("#FFF3EA");guide.Padding=new Padding(18,10,18,8);
        guideText.Dock=DockStyle.Fill;guideText.ForeColor=Teal;
        guideActions=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=38,WrapContents=false,Margin=Padding.Empty};
        guideActions.Controls.Add(ActionButton("Copy chrome://extensions",()=>{Clipboard.SetText("chrome://extensions");ShowToast("Copied. Paste it in the Chrome address bar.");},Coral));
        guideActions.Controls.Add(ActionButton("Copy extension folder",()=>{Clipboard.SetText(System.IO.Path.Combine(Root,"extension"));ShowToast("Copied. Paste it in the Load unpacked folder box.");},Peach));
        guideActions.Controls.Add(ActionButton("Open folder",()=>System.Diagnostics.Process.Start("explorer.exe",Arg(System.IO.Path.Combine(Root,"extension"))),Peach));
        updateNow=ActionButton("Update now",()=>{if(offeredTag!=null)ApplyUpdate(offeredTag);},Coral);
        updateNow.Visible=false;guideActions.Controls.Add(updateNow);
        guide.Controls.Add(guideText);guide.Controls.Add(guideActions);
        body.Controls.Add(guide);
        body.Controls.Add(selection);
        rows.BringToFront();settingsPanel.BringToFront();
        content.Controls.Add(body,0,3);
        var version=new Label{Text="Parcel "+typeof(Parcel).Assembly.GetName().Version.ToString(3),Dock=DockStyle.Bottom,
            Height=31,ForeColor=Color.DimGray,Padding=new Padding(15,0,0,0),TextAlign=ContentAlignment.MiddleLeft};
        var settingsFlow=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=new Padding(14,12,14,4)};
        updateActions.AutoSize=true;updateActions.WrapContents=true;updateActions.MaximumSize=new Size(410,0);
        PopulateSettings(settingsFlow);
        settingsPanel.Controls.Add(settingsFlow);
        settingsPanel.Controls.Add(version);
        fileMenu.BackColor=Cream;fileMenu.ForeColor=Teal;fileMenu.ShowImageMargin=false;fileMenu.Padding=new Padding(5);
        fileMenu.Font=Font;
        FormClosed+=(sender,e)=>{fileMenu.Dispose();fileTips.Dispose();};
        KeyPreview=true;
        KeyDown+=(sender,e)=>{if(!searchBox.Focused)KeysFor(sender,e);};
        // Drop links from a browser or text from anywhere to queue them.
        foreach(Control target in new Control[]{this,rows}){
            target.AllowDrop=true;
            target.DragEnter+=(sender,e)=>{if(!moving&&(e.Data.GetDataPresent(DataFormats.UnicodeText)||e.Data.GetDataPresent(DataFormats.Text)))e.Effect=DragDropEffects.Copy;};
            target.DragDrop+=(sender,e)=>{
                if(moving)return;
                var text=e.Data.GetData(DataFormats.UnicodeText) as string??e.Data.GetData(DataFormats.Text) as string;
                int n=AddText(text,false);
                ShowToast(n>0?"Added "+n+(n==1?" download":" downloads"):"Drop an HTTP or HTTPS link.");
            };
        }
    }

    void UpdateGuide(){
        bool setup=!extensionLoaded;
        bool update=offeredTag!=null&&!applyingUpdate;
        string helpers=helperBusy?(helperStatus??"Preparing video helpers")+"  ·  one-time download of yt-dlp, Deno and FFmpeg":null;
        string text=update?"Parcel "+offeredTag.Substring(1)+" is available. It installs in a few seconds and reopens by itself."
            :setup?"Connect Parcel to Chrome (one time): open chrome://extensions, turn on Developer mode, click Load unpacked and choose the Parcel extension folder. Parcel links up by itself."
            +(helpers!=null?Environment.NewLine+helpers:""):helpers;
        foreach(Control c in guideActions.Controls)c.Visible=update?c==updateNow:setup&&c!=updateNow;
        guideActions.Visible=setup||update;
        guide.Height=update?84:setup?(helpers!=null?122:104):40;
        if(guideText.Text!=(text??""))guideText.Text=text??"";
        guide.Visible=text!=null&&!settingsOpen;
    }
    void Settings(){
        settingsOpen=!settingsOpen;
        if(settingsOpen){searchWasVisible=searchBox.Visible;searchBox.Hide();}
        else searchBox.Visible=searchWasVisible;
        rows.Visible=!settingsOpen;UpdateGuide();
        settingsPanel.Visible=settingsOpen;
        if(settingsOpen)settingsPanel.BringToFront();
        UpdateSelection();
    }
    void ShowUpdate(string message,string tag){
        foreach(Control old in updateActions.Controls.Cast<Control>().ToArray())old.Dispose();
        updateActions.Controls.Add(new Label{Text=message,AutoSize=true,MaximumSize=new Size(385,0),Margin=new Padding(3,8,5,6)});
        if(tag==null)return;
        updateActions.Controls.Add(ActionButton("Update",()=>BeginInvoke(new Action(()=>ApplyUpdate(tag))),Coral));
        updateActions.Controls.Add(ActionButton("Cancel",()=>BeginInvoke(new Action(()=>ShowUpdate("Update canceled.",null))),Cream));
    }
    static SoftButton ActionButton(string text,Action action,Color fill) {
        var button=new SoftButton{Text=text,Fill=fill,Height=34,Width=Math.Max(47,TextRenderer.MeasureText(text,SystemFonts.MessageBoxFont).Width+20),Margin=new Padding(3,0,0,0)};
        button.Click+=(sender,e)=>action();
        return button;
    }

    IEnumerable<Job> Picked(){return jobs.Where(j=>checkedJobs.Contains(j.Id));}
    void SelectJob(Job job,bool toggle,bool range) {
        var ids=displayed.Values.OrderBy(row=>rows.Controls.GetChildIndex(row)).Select(row=>row.Job.Id).ToList();
        int a=ids.IndexOf(selectionAnchor),b=ids.IndexOf(job.Id);
        if(range && a>=0 && b>=0){
            for(int i=Math.Min(a,b);i<=Math.Max(a,b);i++)checkedJobs.Add(ids[i]);
        } else {
            bool wasSelected=checkedJobs.Contains(job.Id);
            if(!toggle)checkedJobs.Clear();
            if(toggle&&wasSelected)checkedJobs.Remove(job.Id);else checkedJobs.Add(job.Id);
            selectionAnchor=job.Id;
        }
        UpdateSelection();
    }
    void UpdateSelection() {
        checkedJobs.IntersectWith(jobs.Select(j=>j.Id));
        foreach(var row in displayed.Values)row.SetSelected(checkedJobs.Contains(row.Job.Id));
        foreach(Control old in selection.Controls.Cast<Control>().ToArray())old.Dispose();
        var jobsPicked=Picked().ToArray();
        selection.Visible=!settingsOpen&&jobsPicked.Length>0;
        if(jobsPicked.Length==0)return;
        bool complete=jobsPicked.All(j=>j.Status=="Complete");
        selection.Controls.Add(new Label{Text=jobsPicked.Length+" selected",AutoSize=true,Margin=new Padding(3,8,7,0)});
        var copy=ActionButton("Copy",()=>ClipboardJobs(Picked().ToArray(),false),Cream);copy.Enabled=complete;
        var cut=ActionButton("Cut",()=>ClipboardJobs(Picked().ToArray(),true),Cream);cut.Enabled=complete;
        selection.Controls.Add(copy);selection.Controls.Add(cut);
        var remove=ActionButton("Remove",()=>BeginInvoke(new Action(()=>RemoveJobs(Picked().ToArray()))),Peach);
        fileTips.SetToolTip(remove,"Remove from the list. Files stay on disk.");
        selection.Controls.Add(remove);
        var delete=ActionButton("Delete",()=>BeginInvoke(new Action(()=>DeleteJobs(Picked().ToArray()))),Peach);
        fileTips.SetToolTip(delete,"Move the files to the Recycle Bin and remove them from the list.");
        selection.Controls.Add(delete);
        selection.Controls.Add(ActionButton("Clear",()=>BeginInvoke(new Action(()=>{checkedJobs.Clear();UpdateSelection();})),Cream));
    }
    void Draw(){
        if(fileMenu.Visible||moving){redrawPending=true;return;}
        redrawPending=false;
        int scroll=-rows.AutoScrollPosition.Y;
        rows.SuspendLayout(); fileTips.RemoveAll();
        foreach(Control old in rows.Controls.Cast<Control>().ToArray())old.Dispose();
        displayed.Clear();
        string filter=searchBox.Text.Trim();
        var view=jobs.Where(j=>j.Name.IndexOf(filter,StringComparison.CurrentCultureIgnoreCase)>=0).ToArray();
        AddGroup("Downloading",view.Where(j=>j.Status=="Downloading").OrderBy(j=>j.Id));
        AddGroup("Needs attention",view.Where(j=>j.Status=="Paused"||j.Status=="Failed"));
        AddGroup("Queue",view.Where(j=>j.Status=="Queued"));
        AddGroup("Completed",view.Where(j=>j.Status=="Complete").Reverse());
        if(rows.Controls.Count==0)rows.Controls.Add(new Label{Text=filter.Length==0?"No downloads yet."+Environment.NewLine+"Paste links with Ctrl+V, drop a link here, or use the Download button on a video in Chrome.":"No matches",Height=filter.Length==0?60:35,ForeColor=Color.DimGray,Margin=new Padding(4,11,0,0)});
        SetRowWidths();UpdateSelection();rows.ResumeLayout();
        rows.AutoScrollPosition=new Point(0,scroll);
    }
    bool redrawPending;
    void AddGroup(string title,IEnumerable<Job> group){
        var items=group.ToArray();
        if(items.Length==0)return;
        var header=new Panel{Height=30,Margin=new Padding(4,6,0,0)};
        header.Controls.Add(new Label{Text=title+"  ("+items.Length+")",Dock=DockStyle.Fill,Font=BoldFont,TextAlign=ContentAlignment.MiddleLeft});
        SoftButton extra=null;
        if(title=="Completed")extra=ActionButton("Clear list",()=>BeginInvoke(new Action(ClearCompleted)),Cream);
        else if(title=="Queue")extra=ActionButton("Pause queue",()=>BeginInvoke(new Action(()=>{foreach(var j in jobs.Where(j=>j.Status=="Queued"))j.Status="Paused";Save();Draw();})),Cream);
        else if(title=="Needs attention"&&items.Length>1)extra=ActionButton("Resume all",()=>BeginInvoke(new Action(ResumeAll)),Cream);
        if(extra!=null){extra.Height=28;extra.Dock=DockStyle.Right;header.Controls.Add(extra);extra.BringToFront();}
        rows.Controls.Add(header);
        foreach(var job in items) {
            var row=new DownloadRow(this,job);displayed.Add(job.Id,row);rows.Controls.Add(row);
            fileTips.SetToolTip(row.NameLabel,job.Name);
        }
    }
    void ClearCompleted(){
        var done=jobs.Where(j=>j.Status=="Complete").ToArray();
        if(done.Length==0)return;
        if(MessageBox.Show("Remove "+done.Length+" completed downloads from the list? Files stay on disk.","Clear list",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        foreach(var j in done)jobs.Remove(j);
        Save();Draw();
    }
    void SetRowWidths(){
        int width=Math.Max(100,rows.ClientSize.Width-rows.Padding.Horizontal-16);
        foreach(Control c in rows.Controls)c.Width=width-c.Margin.Horizontal;
    }
    void UpdateProgress(Job job){
        DownloadRow row;
        if(displayed.TryGetValue(job.Id,out row))row.RefreshStatus();
    }

    sealed class DownloadRow : Panel {
        readonly Parcel owner;
        public readonly Job Job;
        public readonly Label NameLabel;
        readonly Label status;
        readonly CheckBox check;
        readonly Label glyph;
        readonly SoftButton menu;
        readonly SoftButton quick;
        bool updating;
        bool highlighted;
        Point press;
        public DownloadRow(Parcel owner,Job job) {
            this.owner=owner;Job=job;Height=owner.IsActive(job)?66:55;Margin=new Padding(0,0,0,4);
            BackColor=Cream;DoubleBuffered=true;
            check=new CheckBox{Location=new Point(11,16),Size=new Size(18,22),AccessibleName="Select "+job.Name};
            glyph=new Label{Text=job.Status=="Queued"?"⠿":job.Video||job.Name.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase)?"▷":"▤",Location=new Point(33,12),Size=new Size(25,30),Font=GlyphFont,TextAlign=ContentAlignment.MiddleCenter,Cursor=job.Status=="Queued"?Cursors.Hand:Cursors.Default};
            NameLabel=new Label{Text=job.Name,Location=new Point(64,8),Height=22,AutoEllipsis=true,Font=BoldFont};
            status=new Label{Location=new Point(64,30),Height=20,AutoEllipsis=true,ForeColor=job.Status=="Failed"?Color.FromArgb(155,64,48):Color.FromArgb(103,92,85)};
            menu=ActionButton("⋯",()=>owner.MenuFor(job,menuReference()),Cream);
            menu.AccessibleName="Actions for "+job.Name;
            Controls.AddRange(new Control[]{check,glyph,NameLabel,status,menu});
            string action=owner.IsActive(job)?"Pause":job.Status=="Failed"?"Retry":job.Status=="Paused"?"Resume":job.Status=="Complete"&&System.IO.File.Exists(job.Path)?"Show":null;
            if(action!=null){
                quick=ActionButton(action,()=>{
                    if(action=="Pause")owner.PauseJob(job);
                    else if(action=="Show")owner.OpenLocation(job.Path);
                    else owner.ResumeJob(job);
                },Peach);
                quick.AccessibleName=action+" "+job.Name;
                owner.fileTips.SetToolTip(quick,action=="Show"?"Show in folder":action);
                Controls.Add(quick);
            }
            check.Click+=(sender,e)=>{if(!updating)owner.SelectJob(job,true,(ModifierKeys&Keys.Shift)!=0);};
            foreach(Control control in new Control[]{this,glyph,NameLabel,status}){
                control.MouseClick+=(sender,e)=>{
                    if(e.Button==MouseButtons.Right){owner.MenuFor(job,menu);return;}
                    if(e.Button==MouseButtons.Left)owner.SelectJob(job,(ModifierKeys&Keys.Control)!=0,(ModifierKeys&Keys.Shift)!=0);
                };
                control.DoubleClick+=(sender,e)=>owner.OpenJob(job);
                control.AllowDrop=true;
                control.DragOver+=(sender,e)=>e.Effect=e.Data.GetDataPresent("Parcel.Job")?(Job.Status=="Queued"?DragDropEffects.Move:DragDropEffects.None)
                    :!owner.moving&&e.Data.GetDataPresent(DataFormats.UnicodeText)?DragDropEffects.Copy:DragDropEffects.None;
                control.DragDrop+=(sender,e)=>{
                    if(!e.Data.GetDataPresent("Parcel.Job")){
                        var text=e.Data.GetData(DataFormats.UnicodeText) as string;
                        int n=owner.AddText(text,false);
                        owner.ShowToast(n>0?"Added "+n+(n==1?" download":" downloads"):"Drop an HTTP or HTTPS link.");
                        return;
                    }
                    var id=e.Data.GetData("Parcel.Job") as string;
                    var from=owner.jobs.FirstOrDefault(j=>j.Id==id);
                    if(from==null||from==Job||from.Status!="Queued"||Job.Status!="Queued")return;
                    int target=owner.jobs.IndexOf(Job);owner.jobs.Remove(from);owner.jobs.Insert(target,from);
                    owner.Save();owner.redrawPending=true;
                };
            }
            glyph.MouseDown+=(sender,e)=>press=e.Location;
            glyph.MouseMove+=(sender,e)=>{
                if(e.Button!=MouseButtons.Left||Job.Status!="Queued"||owner.moving)return;
                if(Math.Abs(e.Y-press.Y)<4&&Math.Abs(e.X-press.X)<4)return;
                var data=new DataObject();data.SetData("Parcel.Job",Job.Id);
                owner.moving=true;
                try {glyph.DoDragDrop(data,DragDropEffects.Move);}
                finally {owner.moving=false;}
                owner.BeginInvoke(new Action(owner.Draw));
            };
            Resize+=(sender,e)=>LayoutRow();
            LayoutRow();RefreshStatus();
        }
        Control menuReference(){return menu;}
        void LayoutRow(){
            menu.Location=new Point(Math.Max(65,Width-menu.Width-7),8);
            int right=menu.Left;
            if(quick!=null){quick.Location=new Point(Math.Max(65,menu.Left-quick.Width-4),8);right=quick.Left;}
            NameLabel.Width=status.Width=Math.Max(0,right-69);
        }
        public void SetSelected(bool selected){
            updating=true;check.Checked=selected;updating=false;highlighted=selected;
            var color=selected?Peach:owner.IsActive(Job)?ColorTranslator.FromHtml("#FFF0E6"):Cream;
            foreach(var c in new Control[]{check,glyph,NameLabel,status})c.BackColor=color;
            menu.Fill=color;menu.BackColor=color;Invalidate();menu.Invalidate();
            if(quick!=null){quick.BackColor=color;quick.Invalidate();}
        }
        public void RefreshStatus(){
            status.Text=owner.Status(Job);
            status.AccessibleName=status.Text;
            owner.fileTips.SetToolTip(status,status.Text);
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            var fill=highlighted?Peach:owner.IsActive(Job)?ColorTranslator.FromHtml("#FFF0E6"):Cream;
            if(Width<70||Height<20)return;
            using(var brush=new SolidBrush(fill))using(var shape=Rounded(new Rectangle(0,0,Width-1,Height-1),12))e.Graphics.FillPath(brush,shape);
            if(owner.IsActive(Job)&&Job.Total>0){
                int width=Math.Max(0,(quick!=null?quick.Left:menu.Left)-72);int done=(int)(width*Math.Min(1,Math.Max(0,Job.Bytes/(double)Job.Total)));
                using(var track=new SolidBrush(Peach))using(var progress=new SolidBrush(Coral)){
                    e.Graphics.FillRectangle(track,64,Height-9,width,4);
                    e.Graphics.FillRectangle(progress,64,Height-9,done,4);
                }
            }
        }
    }

    static GraphicsPath Rounded(Rectangle r,int diameter) {
        var path=new GraphicsPath();
        int d=Math.Max(1,Math.Min(diameter,Math.Min(r.Width,r.Height)));
        path.AddArc(r.Left,r.Top,d,d,180,90);path.AddArc(r.Right-d,r.Top,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);path.AddArc(r.Left,r.Bottom-d,d,d,90,90);
        path.CloseFigure();return path;
    }
    sealed class SoftButton : Button {
        public Color Fill;
        bool hover;
        public SoftButton(){FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;ForeColor=Teal;Cursor=Cursors.Hand;TabStop=true;}
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            e.Graphics.Clear(BackColor);
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using(var shape=Rounded(new Rectangle(0,0,Width-1,Height-1),13))
            using(var brush=new SolidBrush(hover&&Enabled?ControlPaint.Dark(Fill,0.07f):Fill)){
                e.Graphics.FillPath(brush,shape);
                if(Focused&&ShowFocusCues)using(var pen=new Pen(Teal))e.Graphics.DrawPath(pen,shape);
            }
            TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,Enabled?ForeColor:Color.Gray,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        }
    }
}
