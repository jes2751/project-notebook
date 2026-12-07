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

    void InitializeNotebook(bool existing){
        bool needsDiary=db.Run("SELECT 1 FROM sqlite_master WHERE type='table' AND name='diary_bullet'").Rows.Count==0;
        if(existing&&needsDiary){
            string folder=Path.Combine(root,"backups");
            Directory.CreateDirectory(folder);
            string backup=Path.Combine(folder,"before-v1.9.0-"+DateTime.Now.ToString("yyyyMMdd-HHmmssfff")+"-"+Guid.NewGuid().ToString("N")+".db");
            string pending=backup+".tmp";
            try{db.Snapshot(pending);File.Move(pending,backup);}
            catch(Exception error){
                try{File.Delete(pending);}catch(IOException){}catch(UnauthorizedAccessException){}
                throw new IOException("업무일지 업데이트 전 DB 백업에 실패했습니다. DB를 변경하지 않았습니다. "+error.Message,error);
            }
        }
        db.Transaction(()=>{
            db.Initialize();InitLibrary();InitManagement();
            db.Run("CREATE TABLE IF NOT EXISTS diary_group(id INTEGER PRIMARY KEY,day TEXT NOT NULL,project_id INTEGER NOT NULL REFERENCES project(id));"
                +"CREATE INDEX IF NOT EXISTS diary_group_day ON diary_group(day,id);"
                +"CREATE TABLE IF NOT EXISTS diary_bullet(id INTEGER PRIMARY KEY,group_id INTEGER NOT NULL REFERENCES diary_group(id),position INTEGER NOT NULL,depth INTEGER NOT NULL DEFAULT 0,body TEXT NOT NULL,deleted INTEGER NOT NULL DEFAULT 0,work_id INTEGER UNIQUE REFERENCES item(id));"
                +"CREATE INDEX IF NOT EXISTS diary_bullet_order ON diary_bullet(group_id,position);");
        });
    }

    string NewDiaryGroup(DateTime date,string project){
        string group=null;
        db.Transaction(()=>{
            db.Run("INSERT INTO diary_group(day,project_id) VALUES("+Store.Q(DiaryDay(date))+","+Store.Q(project)+")");
            group=db.Run("SELECT last_insert_rowid()").Rows[0][0].ToString();
            db.Run("INSERT INTO diary_bullet(group_id,position,body) VALUES("+Store.Q(group)+",0,'')");
        });
        return group;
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
        readonly TableLayoutPanel rows=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=1};
        readonly Panel body=new Panel{Dock=DockStyle.Fill,AutoScroll=true,Padding=new Padding(12)};
        readonly Label status=new Label{Dock=DockStyle.Bottom,Height=28,Padding=new Padding(12,3,0,0)};
        readonly Dictionary<string,string> pending=new Dictionary<string,string>();
        bool binding;

        public DiaryWindow(Book parent,DateTime initial,string group,string bullet){
            book=parent;Text="업무일지";Font=book.Font;Size=new Size(1000,650);MinimumSize=new Size(620,380);
            StartPosition=FormStartPosition.CenterParent;BackColor=book.paper;
            day.Value=initial;
            var top=new FlowLayoutPanel{Dock=DockStyle.Top,Height=48,Padding=new Padding(10,7,0,0),AutoScroll=true};
            Button(top,"‹ 전날",()=>day.Value=day.Value.AddDays(-1));top.Controls.Add(day);Button(top,"다음 날 ›",()=>day.Value=day.Value.AddDays(1));
            Button(top,"+ 회의/메모 추가",AddGroup);top.Controls.Add(groups);
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            body.Controls.Add(rows);
            Controls.Add(body);Controls.Add(top);Controls.Add(status);
            day.ValueChanged+=(sender,args)=>Guard(()=>LoadGroups(null,null));
            groups.SelectedIndexChanged+=(sender,args)=>{if(!binding)Guard(()=>LoadRows(null));};
            FormClosing+=(sender,args)=>{if(!Flush()){args.Cancel=true;MessageBox.Show(this,"저장하지 못한 입력이 있습니다. 저장 공간과 접근 권한을 확인한 뒤 다시 닫아 주세요.");}};
            Shown+=(sender,args)=>Guard(()=>LoadGroups(group,bullet));
        }

        bool Flush(){
            try{
                foreach(var entry in pending.ToArray()){
                    book.db.Run("UPDATE diary_bullet SET body="+Store.Q(entry.Value)+" WHERE id="+Store.Q(entry.Key)+" AND deleted=0");
                    pending.Remove(entry.Key);
                }
                status.ForeColor=Color.DimGray;status.Text="자동 저장 · Enter 새 불렛 · Tab 들여쓰기 · Shift+Tab 내어쓰기";
                return true;
            }catch(Exception error){
                status.ForeColor=Color.Maroon;status.Text="저장 실패 · "+error.Message;return false;
            }
        }

        void AddGroup(){
            var choices=book.Options("SELECT id||' · '||name FROM project WHERE archived=0 ORDER BY name");
            if(choices.Length==0){MessageBox.Show(this,"프로젝트를 먼저 추가하세요.");return;}
            var last=book.db.Run("SELECT project_id FROM diary_group ORDER BY id DESC LIMIT 1");
            string preferred=last.Rows.Count==0?book.Project:last.Rows[0][0].ToString();
            var selection=Ask("회의/메모 프로젝트",new[]{"프로젝트"},new[]{choices.FirstOrDefault(x=>x.StartsWith(preferred+" · "))??choices[0]},new Dictionary<string,string[]>{{"프로젝트",choices}});
            if(selection!=null)LoadGroups(book.NewDiaryGroup(day.Value,selection["프로젝트"].Split(' ')[0]),null);
        }

        string GroupId(){return groups.SelectedItem==null?null:groups.SelectedItem.ToString().Split(' ')[0];}
        void LoadGroups(string selected,string bullet){
            Flush();
            binding=true;
            try{
                groups.Items.Clear();
                groups.Items.AddRange(book.Options("SELECT g.id||' · '||COALESCE(p.archived_name,p.name)||' / 회의·메모 '||g.id FROM diary_group g JOIN project p ON p.id=g.project_id WHERE g.day="+Store.Q(DiaryDay(day.Value))+" ORDER BY g.id"));
                if(groups.Items.Count>0){
                    groups.SelectedItem=groups.Items.Cast<string>().FirstOrDefault(x=>x.StartsWith(selected+" · "));
                    if(groups.SelectedIndex<0)groups.SelectedIndex=0;
                }
            }finally{binding=false;}
            LoadRows(bullet);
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
                if(group==null)Append(new Label{Text="이 날짜의 회의 메모가 없습니다. + 회의/메모 추가로 시작하세요.",AutoSize=true,Padding=new Padding(8)});
                else{
                    var bullets=book.DiaryBullets(group,true).Rows.Cast<DataRow>().ToArray();
                    foreach(var row in bullets.Where(row=>row["deleted"].ToString()=="0"))AddRow(group,row,selected);
                    if(!bullets.Any(row=>row["deleted"].ToString()=="0")){
                        var actions=new FlowLayoutPanel{AutoSize=true};Append(actions);
                        Button(actions,"+ 불렛 추가",()=>{string id=null;book.db.Transaction(()=>id=book.InsertDiaryBullet(group,0,0,""));LoadRows(id);});
                    }
                    var deleted=bullets.FirstOrDefault(row=>row["id"].ToString()==selected&&row["deleted"].ToString()=="1");
                    if(deleted!=null)Append(new Label{Text="삭제된 원본 불렛 · "+deleted["body"],AutoSize=true,MaximumSize=new Size(720,0),Padding=new Padding(8)});
                }
                var legacy=book.db.Run("SELECT i.title,i.note,COALESCE(p.archived_name,p.name) AS project FROM item i JOIN project p ON p.id=i.p WHERE i.kind='업무일지' AND i.archived=0 AND i.start="+Store.Q(DiaryDay(day.Value))+" ORDER BY i.id");
                foreach(DataRow row in legacy.Rows){
                    Append(new TextBox{Text=row["project"]+" · "+row["title"]+Environment.NewLine+row["note"],Multiline=true,ReadOnly=true,Height=72,ScrollBars=ScrollBars.Vertical});
                }
            }finally{rows.ResumeLayout();}
        }

        void AddRow(string group,DataRow row,string selected){
            string id=row["id"].ToString(),work=row["work_id"].ToString();
            int depth=Int32.Parse(row["depth"].ToString());
            var line=new TableLayoutPanel{Height=38,ColumnCount=4,BackColor=Color.White,Padding=new Padding(7+depth*18,2,4,2)};
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,22));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,83));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,56));
            var input=new DiaryText{Dock=DockStyle.Fill,Text=pending.ContainsKey(id)?pending[id]:row["body"].ToString(), AccessibleName="불렛 내용"};
            line.Controls.Add(new Label{Text="•",AutoSize=true,Padding=new Padding(2,4,0,0)},0,0);line.Controls.Add(input,1,0);
            var make=Button(line,work==""?"업무로":"업무 생성됨",()=>{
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
            Button(line,"삭제",()=>{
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
