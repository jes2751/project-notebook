using System;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

partial class Book {
    readonly Color navy=Color.FromArgb(23,33,47), blue=Color.FromArgb(37,99,235), paper=Color.FromArgb(244,246,248);
    readonly Panel workspace=new Panel{Dock=DockStyle.Fill}, todayViewport=new Panel{Dock=DockStyle.Fill,AutoScroll=true};
    readonly FlowLayoutPanel sidebar=new FlowLayoutPanel{Dock=DockStyle.Left,FlowDirection=FlowDirection.TopDown,WrapContents=false};
    readonly Panel todayContent=new Panel();
    readonly DataGridView todayDiary=new DataGridView();
    readonly Label[] totals=new Label[4];
    readonly Panel[] tiles=new Panel[4];
    Panel taskCard,deliverableCard,referenceCard,diaryCard;
    FlowLayoutPanel diaryActions;
    Label screenTitle,screenDate;
    bool arrangingToday;

    void ConfigureToday(FlowLayoutPanel top){
        var projectButton=top.Controls.OfType<Button>().First();
        top.Controls.Remove(projectButton);projectButton.Dispose();
        projects.Width=170;
        sidebar.Width=128;sidebar.BackColor=navy;sidebar.Padding=new Padding(10,20,10,10);
        for(int i=0;i<tabs.TabCount;i++){
            int selected=i;
            var nav=Button(sidebar,tabs.TabPages[i].Text,()=>{tabs.SelectTab(selected);RefreshView();});
            nav.AutoSize=false;nav.Width=102;nav.Height=42;nav.Tag=i;nav.Margin=new Padding(2,2,2,6);
            nav.TextAlign=ContentAlignment.MiddleLeft;nav.Padding=new Padding(12,0,0,0);
            nav.FlatStyle=FlatStyle.Flat;nav.FlatAppearance.BorderSize=0;nav.ForeColor=Color.White;
        }
        tabs.Visible=false;
        screenTitle=new Label{Text="오늘",AutoSize=true,Font=new Font(Font.FontFamily,20,FontStyle.Bold),Margin=new Padding(4,0,12,0)};
        screenDate=new Label{AutoSize=true,Margin=new Padding(0,11,22,0),ForeColor=Color.DimGray};
        top.Controls.Add(screenTitle);top.Controls.SetChildIndex(screenTitle,0);
        top.Controls.Add(screenDate);top.Controls.SetChildIndex(screenDate,1);
        top.BackColor=paper;top.Padding=new Padding(16,8,8,2);top.Height=54;top.AutoScroll=true;
        commands.Height=47;commands.Padding=new Padding(16,2,4,2);
        workspace.Controls.Add(grid);workspace.Controls.Add(timeline);workspace.Controls.Add(todayViewport);
        workspace.Controls.Add(commands);workspace.Controls.Add(top);workspace.Controls.Add(emptyHint);
        emptyHint.BringToFront();Controls.Add(workspace);Controls.Add(sidebar);Controls.Add(tabs);
        // Create the handle so programmatic selection also raises SelectedIndexChanged.
        if(tabs.Handle==IntPtr.Zero)throw new InvalidOperationException("Navigation handle was not created.");
        todayViewport.BackColor=paper;todayViewport.Controls.Add(todayContent);
        todayContent.BackColor=paper;
        string[] metrics={"지연","오늘 마감","확인 필요","미해결 이슈"};
        Color[] accents={Color.Firebrick,blue,Color.FromArgb(130,88,0),Color.FromArgb(91,61,140)};
        for(int i=0;i<metrics.Length;i++){
            var tile=new Panel{BackColor=Color.White,BorderStyle=BorderStyle.FixedSingle,Padding=new Padding(12,7,12,6)};
            var value=new Label{Dock=DockStyle.Fill,Font=new Font(Font.FontFamily,21,FontStyle.Bold),ForeColor=accents[i],TextAlign=ContentAlignment.MiddleLeft};
            tile.Controls.Add(value);
            tile.Controls.Add(new Label{Text=metrics[i],Dock=DockStyle.Top,Height=23,ForeColor=Color.FromArgb(60,72,90)});
            totals[i]=value;tiles[i]=tile;todayContent.Controls.Add(tile);
        }
        taskCard=TodayCard("내가 할 일",grid,"표시할 업무나 이슈가 없습니다. 프로젝트가 없다면 더보기에서 먼저 추가하세요.");
        deliverableCard=TodayCard("산출물 마감",summaryDeliverables,"마감이 다가오는 산출물이 없습니다. 산출물 메뉴에서 목표 제출일을 등록할 수 있습니다.");
        referenceCard=TodayCard("알아둘 것",referenceGrid,"업무 추가에서 참여 구분을 참고로 선택하면 여기에 표시됩니다.");
        diaryCard=TodayCard("오늘 업무일지",todayDiary,"오늘 작성한 일지가 없습니다. 일지 작성을 눌러 기록하세요.");
        diaryActions=new FlowLayoutPanel{Dock=DockStyle.Top,Height=41,WrapContents=false};
        Button(diaryActions,"일지 작성",()=>EditItem(false,"업무일지"));
        Button(diaryActions,"이슈 등록",()=>EditItem(false,"이슈"));
        diaryCard.Controls.Add(diaryActions);diaryCard.Controls.SetChildIndex(diaryActions,2);
        foreach(var table in new[]{summaryDeliverables,referenceGrid,todayDiary}){
            StyleTodayGrid(table);
            table.SelectionMode=DataGridViewSelectionMode.FullRowSelect;table.MultiSelect=false;
        }
        summaryDeliverables.CellFormatting+=FormatTodaySide;
        referenceGrid.CellFormatting+=FormatTodaySide;
        AddTodayRecordActions(todayDiary);AddTodayRecordActions(referenceGrid);
        grid.CellFormatting+=FormatTodayTask;
        todayViewport.Resize+=(sender,args)=>ArrangeTodayCards();
    }

    Panel TodayCard(string title,DataGridView table,string instruction){
        var card=new Panel{BorderStyle=BorderStyle.FixedSingle,BackColor=Color.White,Padding=new Padding(12,8,12,8)};
        table.Dock=DockStyle.Fill;card.Controls.Add(table);
        card.Controls.Add(new Label{Text=title,Dock=DockStyle.Top,Height=32,Font=new Font(Font.FontFamily,12,FontStyle.Bold),ForeColor=navy});
        var hint=new Label{Text=instruction,Dock=DockStyle.Fill,ForeColor=Color.DimGray};
        card.Controls.Add(hint);card.Controls.SetChildIndex(hint,0);card.Tag=hint;
        todayContent.Controls.Add(card);
        return card;
    }

    void AddTodayRecordActions(DataGridView table){
        Func<string> key=()=>table.CurrentRow==null?null:Convert.ToString(table.CurrentRow.Cells["ID"].Value);
        Action edit=()=>{string id=key();if(id!=null)EditItem(true,null,id);};
        var menu=new ContextMenuStrip();
        menu.Items.Add("편집",null,(sender,args)=>Guard(edit));
        menu.Items.Add("삭제",null,(sender,args)=>Guard(()=>{string id=key();if(id!=null)RemoveRecord(id);}));
        menu.Items.Add("삭제한 기록 복원",null,(sender,args)=>Guard(()=>RestoreRecord(false)));
        table.ContextMenuStrip=menu;
        table.MouseDown+=(sender,args)=>{
            if(args.Button!=MouseButtons.Right)return;
            var hit=table.HitTest(args.X,args.Y);
            if(hit.RowIndex>=0&&hit.ColumnIndex>=0)table.CurrentCell=table.Rows[hit.RowIndex].Cells[hit.ColumnIndex];
        };
        table.CellDoubleClick+=(sender,args)=>{if(args.RowIndex>=0)Guard(edit);};
        menu.Opening+=(sender,args)=>{menu.Items[0].Enabled=key()!=null;menu.Items[1].Enabled=key()!=null;};
        FormClosed+=(sender,args)=>menu.Dispose();
    }

    void ShowTodayLayout(){
        bool today=Tab=="종합";
        foreach(Button nav in sidebar.Controls.OfType<Button>())
            nav.BackColor=(int)nav.Tag==tabs.SelectedIndex?blue:navy;
        screenTitle.Text=tabs.SelectedTab==null?"오늘":tabs.SelectedTab.Text;
        screenDate.Text=today?DateTime.Today.ToString("yyyy.MM.dd  dddd",new System.Globalization.CultureInfo("ko-KR")):"";
        screenDate.Visible=today;
        commands.BackColor=today?paper:SystemColors.Control;
        if(today&&grid.Parent!=taskCard){taskCard.Controls.Add(grid);taskCard.Controls.SetChildIndex(grid,0);StyleTodayGrid(grid);}
        if(!today&&grid.Parent!=workspace){
            workspace.Controls.Add(grid);grid.SendToBack();
            grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.DisplayedCells;
            grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.None;
            grid.DefaultCellStyle.WrapMode=DataGridViewTriState.False;
            grid.RowTemplate.Height=30;
        }
        todayViewport.Visible=today;
    }

    void StyleTodayGrid(DataGridView table){
        table.ReadOnly=true;table.AllowUserToAddRows=false;table.RowHeadersVisible=false;
        table.BackgroundColor=Color.White;table.BorderStyle=BorderStyle.None;
        table.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
        table.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCells;
        table.DefaultCellStyle.WrapMode=DataGridViewTriState.True;
        table.DefaultCellStyle.Padding=new Padding(5,4,5,4);
        table.GridColor=Color.FromArgb(225,231,238);
        table.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
        table.EnableHeadersVisualStyles=false;
        table.ColumnHeadersDefaultCellStyle.BackColor=paper;
        table.ColumnHeadersDefaultCellStyle.ForeColor=navy;
        table.ColumnHeadersDefaultCellStyle.WrapMode=DataGridViewTriState.True;
        table.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        table.DefaultCellStyle.SelectionBackColor=Color.FromArgb(219,234,254);
        table.DefaultCellStyle.SelectionForeColor=navy;
        table.RowTemplate.Height=32;
    }

    void FormatTodayTask(object sender,DataGridViewCellFormattingEventArgs e){
        if(Tab!="종합"||e.RowIndex<0||!grid.Columns.Contains("마감")||!grid.Columns.Contains("조립체_산출물"))return;
        string column=grid.Columns[e.ColumnIndex].Name;
        var row=grid.Rows[e.RowIndex];
        if(column=="유형")e.Value=Convert.ToString(row.Cells["유형"].Value)=="업무"?row.Cells["참여구분"].Value:row.Cells["유형"].Value;
        if(column=="제목")e.Value=Convert.ToString(e.Value)+"\r\n"+String.Join(" · ",new[]{"프로젝트","단계","조립체_산출물"}.Select(k=>Convert.ToString(row.Cells[k].Value)).Where(x=>x!=""));
        if(column=="상태"){
            string due=Convert.ToString(row.Cells["마감"].Value),review=Convert.ToString(row.Cells["확인"].Value);
            e.Value=String.Join("\r\n",new[]{Convert.ToString(e.Value),String.Join(" · ",new[]{due,review}.Where(x=>x!=""))}.Where(x=>x!=""));
            if(due=="지연"){e.CellStyle.BackColor=Color.MistyRose;e.CellStyle.ForeColor=Color.Maroon;}
            else if(review!=""){e.CellStyle.BackColor=Color.Khaki;e.CellStyle.ForeColor=Color.Black;}
        }
    }

    void FormatTodaySide(object sender,DataGridViewCellFormattingEventArgs args){
        var table=(DataGridView)sender;
        string column=table.Columns[args.ColumnIndex].Name;
        if((column!="제목"&&column!="산출물")||!table.Columns.Contains("프로젝트"))return;
        var row=table.Rows[args.RowIndex];
        string project=Convert.ToString(row.Cells["프로젝트"].Value);
        if(table.Columns.Contains("단계"))project+=" · "+Convert.ToString(row.Cells["단계"].Value);
        args.Value=Convert.ToString(args.Value)+"\r\n"+project;
    }

    void SetSideColumns(DataGridView table,string title,string due,string status){
        foreach(DataGridViewColumn column in table.Columns){
            column.Visible=column.Name==title||column.Name==due||column.Name==status;
            if(column.Name==due){column.MinimumWidth=105;column.FillWeight=28;column.HeaderText="마감일";}
            else if(column.Name==status){column.MinimumWidth=76;column.FillWeight=24;}
            else if(column.Name==title)column.FillWeight=48;
        }
    }

    void RefreshTodayDashboard(Button primary){
        if(primary!=null){primary.FlatStyle=FlatStyle.Flat;primary.FlatAppearance.BorderSize=0;primary.BackColor=blue;primary.ForeColor=Color.White;}
        foreach(DataGridViewColumn column in grid.Columns){
            column.Visible=column.Name=="유형"||column.Name=="제목"||column.Name=="상태";
            if(column.Name=="유형"){column.HeaderText="구분";column.FillWeight=20;}
            if(column.Name=="제목")column.FillWeight=58;
            if(column.Name=="상태")column.FillWeight=26;
        }
        todayDiary.DataSource=db.Run("SELECT i.id ID,p.name 프로젝트,i.title 제목,i.note 내용 FROM item i JOIN project p ON p.id=i.p WHERE "+Filter("p.id")+" AND i.archived=0 AND i.kind='업무일지' AND i.start="+Store.Q(Today)+" ORDER BY i.id DESC");
        if(todayDiary.Columns.Contains("ID"))todayDiary.Columns["ID"].Visible=false;
        SetSideColumns(summaryDeliverables,"산출물","목표제출일","마감");
        SetSideColumns(referenceGrid,"제목","마감일","상태");
        int late=0,dueToday=0,review=0,issues=0;
        foreach(DataGridViewRow row in grid.Rows){
            string kind=Convert.ToString(row.Cells["유형"].Value),due=Convert.ToString(row.Cells["마감"].Value);
            if(kind=="이슈"){issues++;continue;}
            if(due=="지연")late++;
            if(due=="오늘 마감")dueToday++;
            if(Convert.ToString(row.Cells["확인"].Value)=="확인 필요")review++;
        }
        foreach(DataGridViewRow row in summaryDeliverables.Rows){
            string due=Convert.ToString(row.Cells["마감"].Value);
            if(due=="지연")late++;
            if(due=="오늘 마감")dueToday++;
        }
        int[] counts={late,dueToday,review,issues};
        for(int i=0;i<4;i++)totals[i].Text=counts[i].ToString();
        foreach(Button b in diaryActions.Controls.OfType<Button>())b.Enabled=HasProject();
        ShowTodayCard(taskCard,grid);ShowTodayCard(deliverableCard,summaryDeliverables);
        ShowTodayCard(referenceCard,referenceGrid);ShowTodayCard(diaryCard,todayDiary);
        ArrangeTodayCards();
    }

    static void ShowTodayCard(Panel card,DataGridView table){
        var hint=(Label)card.Tag;
        hint.Visible=table.Rows.Count==0;table.Visible=table.Rows.Count>0;
    }

    void ArrangeTodayCards(){
        if(arrangingToday||!todayViewport.Visible)return;
        arrangingToday=true;
        try{
            float dpi;using(var graphics=todayViewport.CreateGraphics())dpi=graphics.DpiX/96f;
            Func<int,int> px=v=>(int)Math.Round(v*dpi);
            int gap=px(14), width=Math.Max(px(270),todayViewport.ClientSize.Width-2*gap-SystemInformation.VerticalScrollBarWidth);

            int n=width>=px(580)?4:2, tileWidth=(width-(n-1)*gap)/n;
            for(int i=0;i<tiles.Length;i++)tiles[i].SetBounds((i%n)*(tileWidth+gap),(i/n)*(px(81)+gap),tileWidth,px(81));
            int y=(4/n)*(px(81)+gap);
            if(width>=px(800)){
                int left=(int)((width-gap)*0.55);
                taskCard.SetBounds(0,y,left,px(348));
                deliverableCard.SetBounds(left+gap,y,width-left-gap,px(174));
                referenceCard.SetBounds(left+gap,y+px(174)+gap,width-left-gap,px(174)-gap);
                y+=px(348)+gap;
            }else{
                taskCard.SetBounds(0,y,width,px(320));y+=px(320)+gap;
                deliverableCard.SetBounds(0,y,width,px(190));y+=px(190)+gap;
                referenceCard.SetBounds(0,y,width,px(190));y+=px(190)+gap;
            }
            diaryCard.SetBounds(0,y,width,px(165));
            todayContent.Size=new Size(width,y+px(165));
            todayViewport.AutoScrollMinSize=new Size(width+2*gap,y+px(165)+2*gap);
            todayContent.Location=new Point(gap+todayViewport.AutoScrollPosition.X,gap+todayViewport.AutoScrollPosition.Y);
        }finally{arrangingToday=false;}
    }
}
