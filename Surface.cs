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
        content.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
        content.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        Controls.Add(content);

        var masthead=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Peach,ColumnCount=2,Padding=new Padding(16,10,14,9),Margin=Padding.Empty};
        masthead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        masthead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        masthead.Controls.Add(new Label{Text="Parcel",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Font=new Font(Font.FontFamily,19,FontStyle.Bold),Margin=Padding.Empty},0,0);
        var actions=new FlowLayoutPanel{AutoSize=true,Anchor=AnchorStyles.Right,WrapContents=false,Margin=Padding.Empty};
        actions.Controls.Add(ActionButton("Search",()=>{if(settingsOpen)Settings();searchBox.Visible=!searchBox.Visible;if(searchBox.Visible)searchBox.Focus();else searchBox.Clear();},Peach));
        actions.Controls.Add(ActionButton("Settings",Settings,Peach));
        actions.Controls.Add(ActionButton("+ Add",Add,Coral));
        masthead.Controls.Add(actions,1,0);
        content.Controls.Add(masthead,0,0);

        searchBox=new TextBox{Dock=DockStyle.Top,Margin=new Padding(18,9,18,4),AccessibleName="Search downloads",Visible=false};
        searchBox.TextChanged+=(sender,e)=>Draw();
        content.Controls.Add(searchBox,0,1);

        selection.AutoSize=false;selection.Dock=DockStyle.Fill;selection.Margin=new Padding(16,6,16,0);selection.Visible=false;
        content.Controls.Add(selection,0,2);

        rows.Dock=DockStyle.Fill;rows.Margin=Padding.Empty;rows.Padding=new Padding(15,8,15,9);
        rows.FlowDirection=FlowDirection.TopDown;rows.WrapContents=false;rows.AutoScroll=true;
        rows.SizeChanged+=(sender,e)=>SetRowWidths();
        var body=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
        body.Controls.Add(rows);
        settingsPanel.Dock=DockStyle.Fill;settingsPanel.Visible=false;
        body.Controls.Add(settingsPanel);
        content.Controls.Add(body,0,3);
        var version=new Label{Text="Parcel "+typeof(Parcel).Assembly.GetName().Version.ToString(3),Dock=DockStyle.Bottom,
            Height=31,ForeColor=Color.DimGray,Padding=new Padding(15,0,0,0),TextAlign=ContentAlignment.MiddleLeft};
        var settingsFlow=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=new Padding(14,0,14,4)};
        updateActions.AutoSize=true;updateActions.WrapContents=true;updateActions.MaximumSize=new Size(410,0);
        PopulateSettings(settingsFlow);
        settingsPanel.Controls.Add(settingsFlow);
        settingsPanel.Controls.Add(version);
        fileMenu.BackColor=Cream;fileMenu.ForeColor=Teal;fileMenu.ShowImageMargin=false;fileMenu.Padding=new Padding(5);
        fileMenu.Font=Font;
        FormClosed+=(sender,e)=>{fileMenu.Dispose();fileTips.Dispose();};
        KeyPreview=true;
        KeyDown+=(sender,e)=>{if(!searchBox.Focused)KeysFor(sender,e);};
    }

    void Settings(){
        settingsOpen=!settingsOpen;
        if(settingsOpen){searchWasVisible=searchBox.Visible;searchBox.Hide();}
        else searchBox.Visible=searchWasVisible;
        rows.Visible=!settingsOpen;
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
        selection.Controls.Add(ActionButton("Delete",()=>BeginInvoke(new Action(()=>DeleteJobs(Picked().ToArray()))),Peach));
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
        if(rows.Controls.Count==0)rows.Controls.Add(new Label{Text=filter.Length==0?"No downloads":"No matches",Height=35,ForeColor=Color.DimGray,Margin=new Padding(4,11,0,0)});
        SetRowWidths();UpdateSelection();rows.ResumeLayout();
        rows.AutoScrollPosition=new Point(0,scroll);
    }
    bool redrawPending;
    void AddGroup(string title,IEnumerable<Job> group){
        var items=group.ToArray();
        if(items.Length==0)return;
        rows.Controls.Add(new Label{Text=title,Height=26,Margin=new Padding(4,8,0,0),Font=new Font(Font,FontStyle.Bold),TextAlign=ContentAlignment.MiddleLeft});
        foreach(var job in items) {
            var row=new DownloadRow(this,job);displayed.Add(job.Id,row);rows.Controls.Add(row);
            fileTips.SetToolTip(row.NameLabel,job.Name);
        }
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
        readonly SoftButton menu;
        bool updating;
        bool highlighted;
        Point press;
        public DownloadRow(Parcel owner,Job job) {
            this.owner=owner;Job=job;Height=job==owner.running?66:55;Margin=new Padding(0,0,0,4);
            BackColor=Cream;DoubleBuffered=true;
            check=new CheckBox{Location=new Point(11,16),Size=new Size(18,22),AccessibleName="Select "+job.Name};
            var glyph=new Label{Text=job.Status=="Queued"?"⠿":job.Video||job.Name.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase)?"▷":"▤",Location=new Point(33,12),Size=new Size(25,30),Font=new Font(Font.FontFamily,14),TextAlign=ContentAlignment.MiddleCenter,Cursor=job.Status=="Queued"?Cursors.Hand:Cursors.Default};
            NameLabel=new Label{Text=job.Name,Location=new Point(64,8),Height=22,AutoEllipsis=true,Font=new Font(Font,FontStyle.Bold)};
            status=new Label{Location=new Point(64,30),Height=20,AutoEllipsis=true,ForeColor=job.Status=="Failed"?Color.FromArgb(155,64,48):Color.FromArgb(103,92,85)};
            menu=ActionButton("⋯",()=>owner.MenuFor(job,menuReference()),Cream);
            menu.AccessibleName="Actions for "+job.Name;
            Controls.AddRange(new Control[]{check,glyph,NameLabel,status,menu});
            check.Click+=(sender,e)=>{if(!updating)owner.SelectJob(job,true,(ModifierKeys&Keys.Shift)!=0);};
            foreach(Control control in new Control[]{this,glyph,NameLabel,status}){
                control.MouseClick+=(sender,e)=>{
                    if(e.Button==MouseButtons.Right){owner.MenuFor(job,menu);return;}
                    if(e.Button==MouseButtons.Left)owner.SelectJob(job,(ModifierKeys&Keys.Control)!=0,(ModifierKeys&Keys.Shift)!=0);
                };
                control.DoubleClick+=(sender,e)=>owner.OpenJob(job);
                control.AllowDrop=true;
                control.DragOver+=(sender,e)=>e.Effect=Job.Status=="Queued"&&e.Data.GetDataPresent("Parcel.Job")?DragDropEffects.Move:DragDropEffects.None;
                control.DragDrop+=(sender,e)=>{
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
            NameLabel.Width=status.Width=Math.Max(0,menu.Left-67);
        }
        public void SetSelected(bool selected){
            updating=true;check.Checked=selected;updating=false;highlighted=selected;
            var color=selected?Peach:Job==owner.running?ColorTranslator.FromHtml("#FFF0E6"):Cream;
            foreach(var c in new Control[]{check,NameLabel,status})c.BackColor=color;
            menu.Fill=color;menu.BackColor=color;Invalidate();menu.Invalidate();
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
            var fill=highlighted?Peach:Job==owner.running?ColorTranslator.FromHtml("#FFF0E6"):Cream;
            if(Width<70||Height<20)return;
            using(var brush=new SolidBrush(fill))using(var shape=Rounded(new Rectangle(0,0,Width-1,Height-1),12))e.Graphics.FillPath(brush,shape);
            if(Job==owner.running&&Job.Total>0){
                int width=Width-78;int done=(int)(width*Math.Min(1,Math.Max(0,Job.Bytes/(double)Job.Total)));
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
            e.Graphics.Clear(Parent==null?Cream:Parent.BackColor);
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
