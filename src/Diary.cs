using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

partial class Book {
    static string DiaryDay(DateTime date){return date.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);}

    const int NotebookSchema = 11100;

    void InitializeNotebook(bool existing){
        int schema=Convert.ToInt32(db.Run("PRAGMA user_version").Rows[0][0]);
        if(schema==NotebookSchema)return;
        if(schema>NotebookSchema)throw new InputNotice("이 데이터베이스는 더 최신 버전의 업무수첩으로 열어 주세요.");

        string backup=existing?BackupBeforeUpgrade():null;
        // Read the retired column only while importing databases made before file reservations were removed.
        var reservations=schema<11000&&HasColumn("ver","ready")?db.Run(
            "SELECT v.id,p.name AS project,d.name AS document,v.n,v.path FROM ver v "
            +"JOIN doc d ON d.id=v.d JOIN project p ON p.id=d.p WHERE COALESCE(v.ready,0)=0 ORDER BY p.name,d.name,v.n")
            :new DataTable();
        if(reservations.Rows.Count>0&&!ConfirmRetiredReservations(reservations,backup))
            throw new OperationCanceledException();

        db.Transaction(()=>{
            foreach(DataRow row in reservations.Rows){
                string id=Store.Q(row["id"].ToString());
                db.Run("DELETE FROM link WHERE v="+id+"; DELETE FROM ver WHERE id="+id);
            }
            db.Initialize();InitLibrary();InitManagement();
            db.Run("CREATE TABLE IF NOT EXISTS diary_group(id INTEGER PRIMARY KEY,day TEXT NOT NULL,project_id INTEGER NOT NULL REFERENCES project(id));"
                +"CREATE INDEX IF NOT EXISTS diary_group_day ON diary_group(day,id);"
                +"CREATE TABLE IF NOT EXISTS diary_bullet(id INTEGER PRIMARY KEY,group_id INTEGER NOT NULL REFERENCES diary_group(id),position INTEGER NOT NULL,depth INTEGER NOT NULL DEFAULT 0,body TEXT NOT NULL,deleted INTEGER NOT NULL DEFAULT 0,work_id INTEGER UNIQUE REFERENCES item(id));"
                +"CREATE INDEX IF NOT EXISTS diary_bullet_order ON diary_bullet(group_id,position);");
            EnsureColumn("diary_group","title","TEXT NOT NULL DEFAULT ''");
            EnsureColumn("project","project_code","TEXT NOT NULL DEFAULT ''");
            EnsureColumn("project","project_year","INTEGER");
            db.Run("PRAGMA user_version="+NotebookSchema);
        });
    }

    string BackupBeforeUpgrade(){
        string folder=Path.Combine(root,"backups");
        string backup=Path.Combine(folder,"before-"+AppVersion+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmssfff")+"-"+Guid.NewGuid().ToString("N")+".db");
        string pending=backup+".tmp";
        try{
            Directory.CreateDirectory(folder);
            db.Snapshot(pending);
            File.Move(pending,backup);
            return backup;
        }catch(Exception error){
            try{File.Delete(pending);}catch(IOException){}catch(UnauthorizedAccessException){}
            throw new IOException("업그레이드 전 DB 백업에 실패했습니다. DB를 변경하지 않았습니다. "+error.Message,error);
        }
    }

    static bool ConfirmRetiredReservations(DataTable reservations,string backup){
        using(var dialog=new Form{Text="미완료 파일 예약",Size=new Size(820,475),MinimumSize=new Size(520,350),StartPosition=FormStartPosition.CenterScreen,Font=new Font("Malgun Gothic",10)}){
            var notice=new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Top,Height=86,ScrollBars=ScrollBars.Vertical,
                Text="미완료 예약 "+reservations.Rows.Count+"건이 있습니다. ‘삭제하고 계속’을 누르면 아래 예약 기록만 제거하고 업그레이드합니다. 디스크에 이미 저장한 파일은 보존됩니다."
                    +Environment.NewLine+"DB 백업: "+backup};
            var list=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,
                Text=String.Join(Environment.NewLine,reservations.Rows.Cast<DataRow>().Select(row=>row["project"]+" / "+row["document"]
                    +" / V"+Convert.ToInt32(row["n"]).ToString("000")+" / "+row["path"]))};
            var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=48,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(8)};
            var cancel=new Button{Text="취소",AutoSize=true,DialogResult=DialogResult.Cancel};
            var proceed=new Button{Text="삭제하고 계속",AutoSize=true,DialogResult=DialogResult.OK};
            actions.Controls.Add(cancel);actions.Controls.Add(proceed);
            dialog.Controls.Add(list);dialog.Controls.Add(notice);dialog.Controls.Add(actions);
            dialog.CancelButton=cancel;dialog.ActiveControl=cancel;
            return dialog.ShowDialog()==DialogResult.OK;
        }
    }

    string NewDiaryGroup(DateTime date,string project,string title=""){
        string group=null;
        db.Transaction(()=>{
            db.Run("INSERT INTO diary_group(day,project_id,title) VALUES("+Store.Q(DiaryDay(date))+","+Store.Q(project)+","+Store.Q(title.Trim())+")");
            group=db.Run("SELECT last_insert_rowid()").Rows[0][0].ToString();
            db.Run("INSERT INTO diary_bullet(group_id,position,body) VALUES("+Store.Q(group)+",0,'')");
        });
        return group;
    }

    const string DiaryGroupLabel="CASE WHEN g.title='' THEN '회의·메모 '||g.id ELSE g.title END";

    DataTable SearchDiaryBullets(string query,string project){
        query=query.Trim();
        return db.Run("SELECT b.id AS bullet_id,g.id AS group_id,g.day AS 날짜,"+ProjectLabel+" AS 프로젝트,"
            +DiaryGroupLabel+" AS 묶음,b.body AS 불렛 FROM diary_bullet b JOIN diary_group g ON g.id=b.group_id "
            +"JOIN project p ON p.id=g.project_id WHERE b.deleted=0 AND "+(query.Length==0?"0":"(instr(lower(b.body),lower("+Store.Q(query)+"))>0 OR "+ProjectLabelMatch(query)+")")
            +(project=="0"?"":" AND g.project_id="+Store.Q(project))+" ORDER BY g.day DESC,g.id DESC,b.position,b.id");
    }

    string[] DiaryGroupChoices(DateTime day,string projectQuery){
        return Options("SELECT g.id||' · '||"+ProjectLabel+"||' / '||("+DiaryGroupLabel+") "
            +"FROM diary_group g JOIN project p ON p.id=g.project_id WHERE g.day="+Store.Q(DiaryDay(day))
            +(projectQuery.Trim()==""?"":" AND "+ProjectLabelMatch(projectQuery))+" ORDER BY g.id");
    }

    DataTable DiaryBullets(string group,bool includeDeleted=false){
        return db.Run("SELECT * FROM diary_bullet WHERE group_id="+Store.Q(group)+(includeDeleted?"":" AND deleted=0")+" ORDER BY position,id");
    }

    DataRow[] DiaryBranch(string id,bool includeDeleted=false){
        var rootBullet=db.Run("SELECT * FROM diary_bullet WHERE id="+Store.Q(id)).Rows[0];
        int position=Int32.Parse(rootBullet["position"].ToString()),depth=Int32.Parse(rootBullet["depth"].ToString());
        var rows=DiaryBullets(rootBullet["group_id"].ToString(),includeDeleted).Rows.Cast<DataRow>()
            .SkipWhile(row=>Int32.Parse(row["position"].ToString())<position).ToArray();
        return rows.Take(1).Concat(rows.Skip(1).TakeWhile(row=>Int32.Parse(row["depth"].ToString())>depth)).ToArray();
    }

    string InsertDiaryBullet(string group,int position,int depth,string body){
        db.Run("UPDATE diary_bullet SET position=position+1 WHERE group_id="+Store.Q(group)+" AND position>="+position);
        db.Run("INSERT INTO diary_bullet(group_id,position,depth,body) VALUES("+Store.Q(group)+","+position+","+depth+","+Store.Q(body)+")");
        return db.Run("SELECT last_insert_rowid()").Rows[0][0].ToString();
    }

    void MoveDiaryBullet(string id,int change){
        var branch=DiaryBranch(id);
        var row=branch[0];
        int depth=Int32.Parse(row["depth"].ToString()),position=Int32.Parse(row["position"].ToString());
        if(depth+change<0||branch.Any(b=>Int32.Parse(b["depth"].ToString())+change>6))return;
        if(change>0){
            var previous=db.Run("SELECT depth FROM diary_bullet WHERE group_id="+Store.Q(row["group_id"].ToString())+" AND deleted=0 AND position<"+position+" ORDER BY position DESC LIMIT 1");
            if(previous.Rows.Count==0||Int32.Parse(previous.Rows[0][0].ToString())<depth)return;
        }
        db.Transaction(()=>{
            foreach(var bullet in branch)db.Run("UPDATE diary_bullet SET depth=depth+("+change+") WHERE id="+Store.Q(bullet["id"].ToString()));
        });
    }

    bool DiaryBranchHasWork(string id){return DiaryBranch(id).Any(row=>row["work_id"].ToString()!="");}

    void DeleteDiaryBullet(string id){
        var branch=DiaryBranch(id);
        db.Transaction(()=>{
            foreach(var row in branch)db.Run("UPDATE diary_bullet SET deleted=1 WHERE id="+Store.Q(row["id"].ToString()));
        });
    }

    static DateTime? SuggestedDiaryDue(string body,DateTime day){
        var match=Regex.Match(body,@"(?<![\d/])(\d{1,2})/(\d{1,2})(?![\d/])(?:\s*까지)?");
        if(!match.Success)return null;
        int month=Int32.Parse(match.Groups[1].Value),date=Int32.Parse(match.Groups[2].Value);
        if(month<1||month>12||date<1||date>31)return null;
        for(int year=day.Year;year<=Math.Min(9999,day.Year+8);year++){
            if(date>DateTime.DaysInMonth(year,month))continue;
            var due=new DateTime(year,month,date);
            if(due>=day.Date)return due;
        }
        return null;
    }

    string ConvertDiaryBullet(string id,DateTime? due){
        string work=null;
        db.Transaction(()=>{
            var rows=db.Run("SELECT b.body,b.work_id,g.day,g.project_id FROM diary_bullet b JOIN diary_group g ON g.id=b.group_id JOIN project p ON p.id=g.project_id WHERE b.id="+Store.Q(id)+" AND b.deleted=0 AND p.archived=0");
            if(rows.Rows.Count!=1)throw new InputNotice("현재 불렛으로 업무를 만들 수 없습니다.");
            var row=rows.Rows[0];
            string title=row["body"].ToString().Trim();Need(title);
            if(row["work_id"].ToString()!="")throw new InputNotice("이미 업무로 만든 불렛입니다.");
            string start=due.HasValue&&due.Value.Date<DateTime.Today?DiaryDay(due.Value):Today;
            db.Run("INSERT INTO item(p,kind,title,stage,start,due,status,note,scope,owner,priority,participation) VALUES("
                +Store.Q(row["project_id"].ToString())+",'업무',"+Store.Q(title)+",'',"+Store.Q(start)+","+Store.Q(due.HasValue?DiaryDay(due.Value):"")+",'예정','','','','보통','담당')");
            work=db.Run("SELECT last_insert_rowid()").Rows[0][0].ToString();
            db.Run("UPDATE diary_bullet SET work_id="+Store.Q(work)+" WHERE id="+Store.Q(id));
        });
        return work;
    }

    DataRow WorkDiary(string work){
        var rows=db.Run("SELECT b.*,g.day FROM diary_bullet b JOIN diary_group g ON g.id=b.group_id WHERE b.work_id="+Store.Q(work));
        return rows.Rows.Count==0?null:rows.Rows[0];
    }

    string WorkDiaryContext(string work){
        var source=WorkDiary(work);if(source==null)return "";
        bool deleted=source["deleted"].ToString()=="1";
        string notes=String.Join(Environment.NewLine,DiaryBranch(source["id"].ToString(),deleted).Skip(1)
            .Select(row=>new String(' ',2*Math.Max(0,Int32.Parse(row["depth"].ToString())-Int32.Parse(source["depth"].ToString())-1))+"• "+row["body"]));
        return deleted?"삭제된 원본 불렛의 메모"+Environment.NewLine+notes:notes;
    }

    void OpenWorkDiary(string work){
        var source=WorkDiary(work);if(source==null)return;
        OpenDiary(DateTime.Parse(source["day"].ToString()),source["group_id"].ToString(),source["id"].ToString());
    }

    void OpenDiary(DateTime initial,string initialGroup=null,string initialBullet=null){
        using(var dialog=new DiaryWindow(this,initial,initialGroup,initialBullet))dialog.ShowDialog();
        RefreshView();
    }
}

partial class Book {
    sealed class DiaryText : TextBox {
        public Action<int> Indent;
        public Action AddBullet;
        public Action<string> PasteLines;
        protected override bool ProcessCmdKey(ref Message message,Keys keys){
            if(keys==Keys.Tab||keys==(Keys.Shift|Keys.Tab)){Indent(keys==Keys.Tab?1:-1);return true;}
            if(keys==Keys.Enter){AddBullet();return true;}
            if((keys==(Keys.Control|Keys.V)||keys==(Keys.Shift|Keys.Insert))&&PasteClipboard())return true;
            return base.ProcessCmdKey(ref message,keys);
        }
        bool PasteClipboard(){
            if(!Clipboard.ContainsText())return false;
            string text=Clipboard.GetText();
            if(text.IndexOfAny(new[]{'\r','\n'})<0)return false;
            PasteLines(text);return true;
        }
        protected override void WndProc(ref Message message){
            if(message.Msg==0x0302&&PasteClipboard())return;
            base.WndProc(ref message);
        }
    }

    sealed class DiaryWindow : Form {
        readonly Book book;
        readonly DateTimePicker day=new DateTimePicker{Format=DateTimePickerFormat.Custom,CustomFormat="yyyy-MM-dd",Width=128};
        readonly ComboBox groups=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=300};
        readonly TextBox projectQuery=new TextBox{Width=155,AccessibleName="일지 프로젝트 찾기"};
        readonly TableLayoutPanel rows=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=1};
        readonly Panel body=new Panel{Dock=DockStyle.Fill,AutoScroll=true,Padding=new Padding(12)};
        readonly Label status=new Label{Dock=DockStyle.Bottom,Padding=new Padding(12,6,12,6),
            TextAlign=ContentAlignment.MiddleLeft,AccessibleName="업무일지 입력 안내"};
        readonly Dictionary<string,string> pending=new Dictionary<string,string>();
        readonly Dictionary<string,string> pendingTitles=new Dictionary<string,string>();
        bool binding;

        public DiaryWindow(Book parent,DateTime initial,string group,string bullet){
            book=parent;Text="업무일지";Font=book.Font;Size=new Size(1000,650);MinimumSize=new Size(620,380);
            AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
            StartPosition=FormStartPosition.CenterParent;BackColor=book.paper;
            day.Value=initial;
            var top=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
                Padding=new Padding(10,7,0,4)};
            Button(top,"‹ 전날",()=>day.Value=day.Value.AddDays(-1));top.Controls.Add(day);Button(top,"다음 날 ›",()=>day.Value=day.Value.AddDays(1));
            Button(top,"+ 회의/메모 추가",AddGroup);top.Controls.Add(groups);Button(top,"불렛 검색",FindBullets);
            top.Controls.Add(new Label{Text="프로젝트 찾기",AutoSize=true,Margin=new Padding(8,9,2,0)});
            projectQuery.Margin=new Padding(3,6,3,3);
            top.Controls.Add(projectQuery);
            projectQuery.TextChanged+=(sender,args)=>{if(!binding)Guard(()=>LoadGroups(GroupId(),null));};
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            body.Controls.Add(rows);
            Controls.Add(body);Controls.Add(top);Controls.Add(status);
            status.TextChanged+=(sender,args)=>SizeStatus();
            status.FontChanged+=(sender,args)=>SizeStatus();
            ClientSizeChanged+=(sender,args)=>SizeStatus();
            SizeStatus();
            day.ValueChanged+=(sender,args)=>{if(!binding)Guard(()=>LoadGroups(null,null));};
            groups.SelectedIndexChanged+=(sender,args)=>{if(!binding)Guard(()=>LoadRows(null));};
            FormClosing+=(sender,args)=>{if(!Flush()){args.Cancel=true;MessageBox.Show(this,"저장하지 못한 입력이 있습니다. 저장 공간과 접근 권한을 확인한 뒤 다시 닫아 주세요.");}};
            Shown+=(sender,args)=>Guard(()=>LoadGroups(group,bullet));
        }

        void SizeStatus(){
            int width=Math.Max(1,ClientSize.Width-status.Padding.Horizontal);
            var text=TextRenderer.MeasureText(status.Text,status.Font,new Size(width,Int32.MaxValue),TextFormatFlags.WordBreak);
            status.Height=Math.Max(status.Font.Height,text.Height)+status.Padding.Vertical;
        }

        bool Flush(){
            try{
                foreach(var entry in pending.ToArray()){
                    book.db.Run("UPDATE diary_bullet SET body="+Store.Q(entry.Value)+" WHERE id="+Store.Q(entry.Key)+" AND deleted=0");
                    pending.Remove(entry.Key);
                }
                foreach(var entry in pendingTitles.ToArray()){
                    book.db.Run("UPDATE diary_group SET title="+Store.Q(entry.Value.Trim())+" WHERE id="+Store.Q(entry.Key));
                    pendingTitles.Remove(entry.Key);
                }
                status.ForeColor=Color.DimGray;status.Text="자동 저장 · Enter 새 불렛 · Tab 들여쓰기 · Shift+Tab 내어쓰기";
                return true;
            }catch(Exception error){
                status.ForeColor=Color.Maroon;status.Text="저장 실패 · "+error.Message;return false;
            }
        }

        void AddGroup(){
            var choices=book.ProjectChoices();
            if(choices.Rows.Count==0){MessageBox.Show(this,"프로젝트를 먼저 추가하세요.");return;}
            var last=book.db.Run("SELECT project_id FROM diary_group ORDER BY id DESC LIMIT 1");
            string preferred=last.Rows.Count==0?book.Project:last.Rows[0][0].ToString();
            var selection=Ask("회의/메모 추가",new[]{"프로젝트","제목 (선택)"},new[]{preferred,""},projectChoices:choices);
            if(selection!=null){
                string group=book.NewDiaryGroup(day.Value,selection["프로젝트"],selection["제목 (선택)"]);
                binding=true;
                try{projectQuery.Clear();}
                finally{binding=false;}
                LoadGroups(group,null);
            }
        }

        string GroupId(){return groups.SelectedItem==null?null:groups.SelectedItem.ToString().Split(' ')[0];}
        void LoadGroups(string selected,string bullet){
            Flush();
            binding=true;
            try{
                groups.Items.Clear();
                groups.Items.AddRange(book.DiaryGroupChoices(day.Value,projectQuery.Text));
                if(groups.Items.Count>0){
                    groups.SelectedItem=groups.Items.Cast<string>().FirstOrDefault(x=>x.StartsWith(selected+" · "));
                    if(groups.SelectedIndex<0)groups.SelectedIndex=0;
                }
            }finally{binding=false;}
            LoadRows(bullet);
        }

        void FindBullets(){
            if(!Flush())return;
            using(var dialog=new Form{Text="불렛 검색",Font=Font,Size=new Size(930,500),MinimumSize=new Size(620,360),StartPosition=FormStartPosition.CenterParent,BackColor=book.paper}){
                var toolbar=new FlowLayoutPanel{Dock=DockStyle.Top,Height=48,Padding=new Padding(9,7,0,0)};
                var query=new TextBox{Width=260,AccessibleName="검색어"};
                var project=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=215,AccessibleName="검색 프로젝트"};
                project.DisplayMember="name";project.ValueMember="id";
                project.DataSource=book.ProjectChoices(all:true,includeArchived:true);
                project.SelectedIndex=0;
                var result=new DataGridView{Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,RowHeadersVisible=false,MultiSelect=false,
                    BackgroundColor=Color.White,SelectionMode=DataGridViewSelectionMode.FullRowSelect,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
                    ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                    ColumnHeadersHeight=TextRenderer.MeasureText("불렛",Font).Height+14,
                    AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.None,AccessibleName="불렛 검색 결과"};
                result.RowTemplate.Height=TextRenderer.MeasureText("불렛",Font).Height+10;
                var hint=new Label{Dock=DockStyle.Bottom,Height=32,Padding=new Padding(10,5,0,0),Text="불렛 내용, 프로젝트명, 코드 또는 연도를 입력하세요."};
                Action search=()=>{
                    var matches=book.SearchDiaryBullets(query.Text,Convert.ToString(project.SelectedValue));
                    result.DataSource=matches;
                    if(matches.Rows.Count>0){
                        result.Columns["bullet_id"].Visible=false;result.Columns["group_id"].Visible=false;
                        result.Columns["날짜"].FillWeight=15;result.Columns["프로젝트"].FillWeight=22;result.Columns["묶음"].FillWeight=25;result.Columns["불렛"].FillWeight=48;
                        result.ClearSelection();
                    }
                    hint.Text=query.Text.Trim()==""?"불렛 내용, 프로젝트명, 코드 또는 연도를 입력하세요.":matches.Rows.Count==0?"일치하는 불렛이 없습니다.":matches.Rows.Count+"건 · 결과를 선택해 원본 불렛을 엽니다.";
                };
                DataRow selected=null;
                Action open=()=>{
                    if(result.SelectedRows.Count!=1)return;
                    selected=((DataRowView)result.SelectedRows[0].DataBoundItem).Row;
                    dialog.DialogResult=DialogResult.OK;
                };
                toolbar.Controls.Add(query);toolbar.Controls.Add(project);
                dialog.AcceptButton=Button(toolbar,"검색",search);
                Button(toolbar,"불렛 열기",open);
                project.SelectedIndexChanged+=(sender,args)=>Guard(search);
                result.CellDoubleClick+=(sender,args)=>{if(args.RowIndex>=0)Guard(open);};
                result.KeyDown+=(sender,args)=>{if(args.KeyCode==Keys.Enter){args.SuppressKeyPress=true;Guard(open);}};
                dialog.Controls.Add(result);dialog.Controls.Add(toolbar);dialog.Controls.Add(hint);dialog.ActiveControl=query;
                if(dialog.ShowDialog(this)!=DialogResult.OK||selected==null)return;
                binding=true;
                try{
                    projectQuery.Clear();
                    day.Value=DateTime.ParseExact(selected["날짜"].ToString(),"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
                }
                finally{binding=false;}
                LoadGroups(selected["group_id"].ToString(),selected["bullet_id"].ToString());
            }
        }

        void AddTitle(string group){
            var title=new TextBox{AccessibleName="회의/메모 제목",Dock=DockStyle.Fill,
                Text=pendingTitles.ContainsKey(group)?pendingTitles[group]:book.db.Run("SELECT title FROM diary_group WHERE id="+Store.Q(group)).Rows[0][0].ToString()};
            var bar=new TableLayoutPanel{ColumnCount=2,Height=38};
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,125));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            bar.Controls.Add(new Label{Text="회의/메모 제목",AutoSize=true,Padding=new Padding(3,5,0,0)},0,0);
            bar.Controls.Add(title,1,0);Append(bar);
            title.TextChanged+=(sender,args)=>{pendingTitles[group]=title.Text;Flush();};
            title.Validated+=(sender,args)=>{
                if(GroupId()!=group||!Flush())return;
                string label=book.db.Run("SELECT g.id||' · '||"+ProjectLabel+"||' / '||("+DiaryGroupLabel+") FROM diary_group g JOIN project p ON p.id=g.project_id WHERE g.id="+Store.Q(group)).Rows[0][0].ToString();
                if(label==groups.SelectedItem.ToString())return;
                binding=true;
                try{int index=groups.SelectedIndex;groups.Items[index]=label;groups.SelectedIndex=index;}
                finally{binding=false;}
            };
        }

        void Append(Control control){
            control.Margin=new Padding(0,0,0,6);
            control.Dock=DockStyle.Top;
            rows.Controls.Add(control,0,rows.RowCount++);
        }

        void LoadRows(string selected){
            rows.SuspendLayout();
            try{
                foreach(Control control in rows.Controls.Cast<Control>().ToArray())control.Dispose();
                rows.RowStyles.Clear();rows.RowCount=0;
                var group=GroupId();
                if(group==null)Append(new Label{Text=projectQuery.Text.Trim()==""?"이 날짜의 회의 메모가 없습니다. + 회의/메모 추가로 시작하세요.":"일치하는 회의/메모가 없습니다.",AutoSize=true,Padding=new Padding(8)});
                else{
                    AddTitle(group);
                    var bullets=book.DiaryBullets(group,true).Rows.Cast<DataRow>().ToArray();
                    foreach(var row in bullets.Where(row=>row["deleted"].ToString()=="0"))AddRow(group,row,selected);
                    if(!bullets.Any(row=>row["deleted"].ToString()=="0")){
                        var actions=new FlowLayoutPanel{AutoSize=true};Append(actions);
                        Button(actions,"+ 불렛 추가",()=>{string id=null;book.db.Transaction(()=>id=book.InsertDiaryBullet(group,0,0,""));LoadRows(id);});
                    }
                    var deleted=bullets.FirstOrDefault(row=>row["id"].ToString()==selected&&row["deleted"].ToString()=="1");
                    if(deleted!=null)Append(new Label{Text="삭제된 원본 불렛 · "+deleted["body"],AutoSize=true,MaximumSize=new Size(720,0),Padding=new Padding(8)});
                }
                var legacy=book.db.Run("SELECT i.title,i.note,"+ProjectLabel+" AS project FROM item i JOIN project p ON p.id=i.p WHERE i.kind='업무일지' AND i.archived=0 AND i.start="+Store.Q(DiaryDay(day.Value))+(projectQuery.Text.Trim()==""?"":" AND "+ProjectLabelMatch(projectQuery.Text))+" ORDER BY i.id");
                foreach(DataRow row in legacy.Rows){
                    Append(new TextBox{Text=row["project"]+" · "+row["title"]+Environment.NewLine+row["note"],Multiline=true,ReadOnly=true,Height=72,ScrollBars=ScrollBars.Vertical});
                }
            }finally{rows.ResumeLayout();}
        }

        static Button BulletButton(TableLayoutPanel line,int column,string text,Action action){
            var button=Button(line,text,action);
            button.AutoSizeMode=AutoSizeMode.GrowAndShrink;
            button.Padding=new Padding(6,3,6,3);
            button.Anchor=AnchorStyles.Left;
            line.SetCellPosition(button,new TableLayoutPanelCellPosition(column,0));
            return button;
        }

        void AddRow(string group,DataRow row,string selected){
            string id=row["id"].ToString(),work=row["work_id"].ToString();
            int depth=Int32.Parse(row["depth"].ToString());
            var line=new TableLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=4,RowCount=1,
                BackColor=Color.White,Padding=new Padding(7+depth*18,3,4,3)};
            line.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,22));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var input=new DiaryText{Dock=DockStyle.Fill,Text=pending.ContainsKey(id)?pending[id]:row["body"].ToString(), AccessibleName="불렛 내용"};
            line.Controls.Add(new Label{Text="•",AutoSize=true,Padding=new Padding(2,4,0,0)},0,0);line.Controls.Add(input,1,0);
            var make=BulletButton(line,2,work==""?"업무로":"업무 생성됨",()=>{
                if(!Flush())return;
                string title=input.Text.Trim();Need(title);
                DateTime? due=SuggestedDiaryDue(title,day.Value.Date);
                if(due.HasValue){
                    var confirm=MessageBox.Show(this,"제안한 마감일 "+DiaryDay(due.Value)+"\n예: 마감일 확정   아니요: 날짜 없이 저장", "업무로 만들기",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2);
                    if(confirm==DialogResult.Cancel)return;
                    if(confirm==DialogResult.No)due=null;
                }
                book.ConvertDiaryBullet(id,due);LoadRows(id);
            });
            make.Enabled=work=="";
            BulletButton(line,3,"삭제",()=>{
                bool linked=book.DiaryBranchHasWork(id);
                string prompt=linked?"불렛과 하위 메모를 지웁니다. 이 불렛에서 만든 업무는 유지됩니다.":"불렛과 하위 메모를 지울까요?";
                if(!Flush()||MessageBox.Show(this,prompt,"불렛 삭제",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
                book.DeleteDiaryBullet(id);LoadRows(null);
            });
            Append(line);
            input.TextChanged+=(sender,args)=>{pending[id]=input.Text;Flush();};
            input.Indent=change=>Guard(()=>{if(Flush()){book.MoveDiaryBullet(id,change);LoadRows(id);}});
            input.AddBullet=()=>Guard(()=>{
                if(!Flush())return;
                int next=book.DiaryBranch(id,true).Max(value=>Int32.Parse(value["position"].ToString()))+1;
                string added=null;book.db.Transaction(()=>added=book.InsertDiaryBullet(group,next,depth,""));LoadRows(added);
            });
            input.PasteLines=value=>Guard(()=>{
                if(!Flush())return;
                var lines=Regex.Split(value,@"\r\n|\n|\r").Select(s=>Regex.Replace(s.Trim(),@"^(?:[-*•]\s+)","")).Where(s=>s!="").ToArray();
                if(lines.Length==0)return;
                string first=input.Text.Substring(0,input.SelectionStart),last=input.Text.Substring(input.SelectionStart+input.SelectionLength);
                int next=book.DiaryBranch(id,true).Max(b=>Int32.Parse(b["position"].ToString()))+1;
                string added=id;
                book.db.Transaction(()=>{
                    book.db.Run("UPDATE diary_bullet SET body="+Store.Q(first+lines[0]+(lines.Length==1?last:""))+" WHERE id="+Store.Q(id));
                    for(int i=1;i<lines.Length;i++)added=book.InsertDiaryBullet(group,next++,depth,lines[i]+(i==lines.Length-1?last:""));
                });
                LoadRows(added);
            });
            if(id==selected){input.Focus();input.SelectionStart=input.Text.Length;body.ScrollControlIntoView(line);}
        }
    }
}
