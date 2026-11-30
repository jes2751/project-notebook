using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

partial class Book {
    string scheduleView="업무",recordView="업무일지",fileView="파일·버전";
    readonly ContextMenuStrip viewMenu=new ContextMenuStrip();
    readonly Label emptyHint=new Label{Dock=DockStyle.Bottom,Height=30,Padding=new Padding(8,5,0,0)};

    void ConfigureScreen(){

        grid.ContextMenuStrip=viewMenu;timeline.ContextMenuStrip=viewMenu;
        grid.MouseDown+=(sender,args)=>{
            if(args.Button!=MouseButtons.Right)return;
            var hit=grid.HitTest(args.X,args.Y);
            if(hit.RowIndex>=0 && hit.ColumnIndex>=0)grid.CurrentCell=grid.Rows[hit.RowIndex].Cells[hit.ColumnIndex];
        };
        viewMenu.Opening+=(sender,args)=>{
            foreach(ToolStripMenuItem entry in viewMenu.Items){
                var enabled=entry.Tag as Func<bool>;entry.Enabled=enabled==null||enabled();
            }
        };
        grid.CellFormatting+=FormatStatus;
        summaryDeliverables.CellFormatting+=FormatStatus;
        FormClosed+=(sender,args)=>viewMenu.Dispose();
    }

    void More(string text,Action action,Func<bool> enabled=null){
        var entry=new ToolStripMenuItem(text){Tag=enabled};
        entry.Click+=(sender,args)=>Guard(action);
        viewMenu.Items.Add(entry);
    }

    void BuildViewMenu(){
        foreach(ToolStripItem entry in viewMenu.Items.Cast<ToolStripItem>().ToArray()){viewMenu.Items.Remove(entry);entry.Dispose();}
        string section=tabs.SelectedTab==null?"오늘":tabs.SelectedTab.Text;
        if(section=="일정")AddViewChoice(new[]{"업무","간트"},scheduleView,v=>scheduleView=v);
        if(section=="기록")AddViewChoice(new[]{"업무일지","이슈"},recordView,v=>recordView=v);
        if(section=="자료")AddViewChoice(new[]{"파일·버전","설계 자료실"},fileView,v=>fileView=v);
        More("프로젝트 추가",NewProject);
        More("프로젝트 이름 변경",()=>ManageProject(false),HasProject);
        More("프로젝트 삭제",()=>ManageProject(true),HasProject);
        More("삭제한 프로젝트 복원",RestoreProject);
        More("백업 용량",ShowBackupSpace);
        More("보관 폴더",()=>Folder(root));
    }

    void FinishView(){
        var primary=commands.Controls.OfType<Button>().FirstOrDefault();
        if(primary!=null)commands.Controls.SetChildIndex(primary,0);
        Button more=null;
        more=Button(commands,"더보기 ▾",()=>viewMenu.Show(more,new Point(0,more.Height)));
        if(primary!=null){
            primary.FlatStyle=FlatStyle.Flat;primary.FlatAppearance.BorderSize=0;
            primary.BackColor=blue;primary.ForeColor=Color.White;
        }
        if(Tab=="종합")RefreshTodayDashboard();
        else if(Tab!="간트")ApplySectionColumns();
        UpdateEmptyHint();
    }

    void ApplySectionColumns(){
        string[] columns=null;
        if(Tab=="업무")columns=new[]{"제목","시작일","마감일","프로젝트","참여구분","상태","마감","확인","단계","조립체_산출물","담당","우선순위","선행작업","내용"};
        if(Tab=="업무일지")columns=new[]{"제목","시작일","프로젝트","내용"};
        if(Tab=="이슈")columns=new[]{"제목","시작일","마감일","프로젝트","상태","담당","우선순위","내용"};

        grid.SuspendLayout();
        try{
            foreach(DataGridViewColumn column in grid.Columns){
                column.Visible=column.Name!="ID"&&(columns==null||Array.IndexOf(columns,column.Name)>=0);
                column.MinimumWidth=44;
                column.FillWeight=8;
                column.HeaderText=column.Name;
            }
            if(columns!=null){
                for(int i=0;i<columns.Length;i++)if(grid.Columns.Contains(columns[i]))grid.Columns[columns[i]].DisplayIndex=i;
            }
            SetSectionWidth("제목",Tab=="업무"?122:150,24);
            SetSectionWidth("문서",130,26);
            SetSectionWidth("자료명",130,26);
            SetSectionWidth("산출물",145,26);
            SetSectionWidth("내용",Tab=="업무"?64:86,14);
            SetSectionWidth("프로젝트",Tab=="업무"?60:70,10);
            SetSectionWidth("참여구분",69,8);
            SetSectionWidth("상태",64,8);
            SetSectionWidth("확인",60,8);
            SetSectionWidth("선행작업",52,8);
            SetSectionWidth("조립체_산출물",62,10);
            foreach(string name in new[]{"시작일","마감일","목표제출일","발행일"}){
                SetSectionWidth(name,TextRenderer.MeasureText("9999-99-99",grid.Font).Width+14,9);
            }
            if(Tab=="업무일지"&&grid.Columns.Contains("시작일"))grid.Columns["시작일"].HeaderText="일자";
            if(grid.Columns.Contains("조립체_산출물"))grid.Columns["조립체_산출물"].HeaderText="조립체 / 산출물";
            grid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;
            grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
            grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.DisplayedCells;
        }finally{grid.ResumeLayout();}
    }

    void SetSectionWidth(string name,int minimum,float weight){
        if(!grid.Columns.Contains(name))return;
        var column=grid.Columns[name];
        column.MinimumWidth=minimum;
        column.FillWeight=weight;
    }

    void AddViewChoice(string[] choices,string current,Action<string> select){
        var choice=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=123};
        choice.Items.AddRange(choices);
        choice.SelectedItem=current;
        choice.SelectedIndexChanged+=(sender,args)=>Guard(()=>{select(choice.Text);RefreshView();});
        commands.Controls.Add(choice);
    }

    void UpdateEmptyHint(){
        bool empty=Tab=="간트"?Convert.ToInt32(timeline.Tag)==0:grid.Rows.Count==0;
        emptyHint.Visible=empty&&Tab!="종합";
        if(!empty)return;
        if(Tab=="설계 자료실")emptyHint.Text="자료 추가를 누르거나 탐색기에서 파일을 끌어 놓으세요.";
        else if(!HasProject())emptyHint.Text="더보기에서 프로젝트 추가를 눌러 시작하세요.";
        else if(Tab=="종합")emptyHint.Text="표시할 업무·이슈·일지가 없습니다. 상단에서 새 기록을 추가할 수 있습니다.";
        else if(Tab=="간트")emptyHint.Text="이 기간에 일정이 없습니다. 기간을 이동하거나 일정을 추가하세요.";
        else if(Tab=="파일·버전")emptyHint.Text="파일 추가를 누르거나 파일을 목록에 끌어 놓으세요.";
        else if(Tab=="산출물")emptyHint.Text="산출물 추가를 눌러 목표 제출일을 등록하세요.";
        else emptyHint.Text="상단의 추가 버튼을 눌러 첫 기록을 작성하세요.";
    }

    static void FormatStatus(object sender,DataGridViewCellFormattingEventArgs args){
        string value=Convert.ToString(args.Value);
        if(value=="지연"){args.CellStyle.BackColor=Color.MistyRose;args.CellStyle.ForeColor=Color.Maroon;}
        if(value=="확인 필요"){args.CellStyle.BackColor=Color.Khaki;args.CellStyle.ForeColor=Color.Black;}
    }


    void EnsureColumn(string table,string name,string type){
        if(!db.Run("PRAGMA table_info("+table+")").Rows.Cast<DataRow>().Any(r=>r["name"].ToString()==name)){
            db.Run("ALTER TABLE "+table+" ADD COLUMN "+name+" "+type);
        }
    }

    void InitManagement(){
        EnsureColumn("doc","category","TEXT NOT NULL DEFAULT '미분류'");
        EnsureColumn("project","archived","INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("ver","archived","INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("ref_ver","archived","INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("project","archived_name","TEXT");
        EnsureColumn("doc","archived_name","TEXT");
        EnsureColumn("ref_doc","archived_name","TEXT");
        db.Run("UPDATE project SET archived_name=name,name=char(31)||lower(hex(randomblob(16))) WHERE archived=1 AND archived_name IS NULL");
        ArchiveEmptyDocuments(false);
        ArchiveEmptyDocuments(true);
        EnsureColumn("item","participation","TEXT NOT NULL DEFAULT '담당'");
        EnsureColumn("item","archived","INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("item","review_needed","INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("item","predecessor","INTEGER REFERENCES item(id)");
        db.Run("CREATE TABLE IF NOT EXISTS deliverable(id INTEGER PRIMARY KEY,p INTEGER NOT NULL REFERENCES project(id),title TEXT NOT NULL,stage TEXT NOT NULL,scope TEXT NOT NULL,target TEXT NOT NULL,status TEXT NOT NULL)");
        EnsureColumn("deliverable","archived","INTEGER NOT NULL DEFAULT 0");
    }

    bool ConfirmRemoval(string message){
        return MessageBox.Show(this,message,"삭제 확인",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    }

    void ManageProject(bool remove){
        string p=Pid();if(p==null)return;
        string key=Store.Q(p);
        string name=db.Run("SELECT name FROM project WHERE id="+key).Rows[0][0].ToString();
        if(remove){
            if(!ConfirmRemoval("프로젝트 ‘"+name+"’를 목록에서 삭제할까요? 업무·산출물·파일 기록은 함께 숨겨집니다. 연결 기록과 보관 파일은 DB와 저장 폴더에 보존됩니다."))return;
            db.Run("UPDATE project SET archived=1,archived_name=name,name=char(31)||lower(hex(randomblob(16))) WHERE id="+key);
        }else{
            var entry=Ask("프로젝트 이름 변경",new[]{"프로젝트명"},new[]{name});
            if(entry==null)return;
            db.Run("UPDATE project SET name="+Store.Q(AvailableName("project","name","1=1",entry["프로젝트명"],key,false))+" WHERE id="+key);
        }
        LoadProjects();RefreshView();
    }

    void RemoveItem(){RemoveRecord(Selected());}

    void RemoveRecord(string recordId){
        string id=Store.Q(recordId);
        string name=db.Run("SELECT title FROM item WHERE id="+id).Rows[0][0].ToString();
        if(!ConfirmRemoval("‘"+name+"’를 목록에서 삭제할까요? 복원하면 파일·참고자료 연결, 변경 이력과 선행 작업 관계가 다시 표시됩니다."))return;
        SetArchived("item",id,true);
        RefreshView();
    }

    void ManageFile(bool library,bool remove){
        var entry=library?RefRow():Version();
        string name=entry[library?"title":"name"].ToString(),doc=Store.Q(entry["d"].ToString());
        if(remove){
            string id=Store.Q(entry["id"].ToString());
            string versions=library?"ref_ver":"ver";
            bool reservation=!library&&entry["ready"].ToString()=="0";
            if(!ConfirmRemoval("‘"+name+"’의 선택한 "+(reservation?"ZIP 예약":"버전")+"을 삭제할까요? 목록과 연결 기록에서 숨기며, 복원하면 기존 연결도 다시 표시됩니다."))return;
            db.Transaction(()=>{
                db.Run("UPDATE "+versions+" SET archived=1 WHERE id="+id);
                ArchiveEmptyDocuments(library);
            });
        }else{
            var answer=Ask("문서 이름 변경 · 모든 버전에 적용",new[]{"제목"},new[]{name});
            if(answer==null)return;
            string title=Store.Q(answer["제목"]);
            string duplicate=library?"SELECT 1 FROM ref_doc WHERE title="+title+" AND id<>"+doc:
                "SELECT 1 FROM doc WHERE name="+title+" AND p="+Store.Q(entry["p"].ToString())+" AND id<>"+doc;
            if(db.Run(duplicate).Rows.Count>0)throw new InputNotice("같은 이름의 문서가 이미 있습니다.");
            db.Run(library?"UPDATE ref_doc SET title="+title+" WHERE id="+doc:"UPDATE doc SET name="+title+" WHERE id="+doc);
        }
        RefreshView();
    }

    void ArchiveEmptyDocuments(bool library){
        string docs=library?"ref_doc":"doc",versions=library?"ref_ver":"ver",name=library?"title":"name";
        db.Run("UPDATE "+docs+" SET archived_name="+name+","+name+"=char(31)||lower(hex(randomblob(16))) WHERE archived_name IS NULL AND EXISTS(SELECT 1 FROM "+versions+" WHERE d="+docs+".id) AND NOT EXISTS(SELECT 1 FROM "+versions+" WHERE d="+docs+".id AND archived=0)");
    }

    string AvailableName(string table,string column,string scope,string name,string exceptId,bool restore){
        string preferred=name;
        int suffix=1;
        while(db.Run("SELECT 1 FROM "+table+" WHERE "+column+"="+Store.Q(name)+" COLLATE NOCASE AND ("+scope+") AND id<>"+exceptId).Rows.Count>0){
            if(!restore)throw new InputNotice("같은 이름이 이미 있습니다. 다른 이름을 입력하세요.");
            name=preferred+" (복원 "+suffix++ +")";
        }
        return name;
    }

    void RestoreProject(){
        string selected=Pick("복원할 프로젝트",Options("SELECT id||' · '||archived_name FROM project WHERE archived=1 ORDER BY archived_name,id"));
        if(selected==null)return;
        string id=Store.Q(selected);
        string original=db.Run("SELECT archived_name FROM project WHERE id="+id).Rows[0][0].ToString();
        string name=AvailableName("project","name","archived=0",original,id,true);
        db.Run("UPDATE project SET archived=0,archived_name=NULL,name="+Store.Q(name)+" WHERE id="+id);
        LoadProjects();projects.SelectedValue=selected;RefreshView();
        MessageBox.Show(this,"프로젝트를 복원했습니다.\n"+name,"복원");
    }

    void RestoreFile(bool library){
        string docs=library?"ref_doc":"doc",versions=library?"ref_ver":"ver",nameColumn=library?"title":"name";
        string joins=" FROM "+versions+" v JOIN "+docs+" d ON d.id=v.d"+(library?"":" JOIN project p ON p.id=d.p");
        string scope=library?"1=1":Filter("p.id");
        string label="COALESCE(d.archived_name,d."+nameColumn+")";
        string selected=Pick("복원할 파일 버전 또는 예약",Options("SELECT v.id||' · '||"+(library?"":"p.name||' / '||")+label+"||' · '||printf('V%03d',v.n)"+joins+" WHERE v.archived=1 AND "+scope+" ORDER BY v.id DESC"));
        if(selected==null)return;
        string id=Store.Q(selected);
        var row=db.Run("SELECT d.id, d.archived_name,"+label+(library?"":",d.p")+joins+" WHERE v.id="+id).Rows[0];
        string doc=Store.Q(row[0].ToString()),name=row[2].ToString();
        if(row[1].ToString()!=""){
            name=AvailableName(docs,nameColumn,library?"1=1":"p="+Store.Q(row[3].ToString()),name,doc,true);
        }
        db.Transaction(()=>{
            db.Run("UPDATE "+docs+" SET "+nameColumn+"="+Store.Q(name)+",archived_name=NULL WHERE id="+doc);
            db.Run("UPDATE "+versions+" SET archived=0 WHERE id="+id);
        });
        RefreshView();
        MessageBox.Show(this,"버전을 복원했습니다.\n"+name,"복원");
    }

    
    readonly DataGridView referenceGrid=new DataGridView{
        Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,RowHeadersVisible=false,
        AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,BackgroundColor=Color.White
    };

    void RefreshReferenceNotes(){
        if(Tab!="종합")return;
        referenceGrid.DataSource=db.Run("SELECT i.id ID,p.name 프로젝트,i.title 제목,i.participation 참여구분,i.due 마감일,i.status 상태 FROM item i JOIN project p ON p.id=i.p WHERE "+Filter("p.id")+" AND i.archived=0 AND i.kind='업무' AND i.participation='참고' AND i.status<>'완료' ORDER BY i.id DESC");
        if(referenceGrid.Columns.Contains("ID"))referenceGrid.Columns["ID"].Visible=false;

    }

    readonly DataGridView summaryDeliverables=new DataGridView{
        Dock=DockStyle.Bottom,Height=158,ReadOnly=true,AllowUserToAddRows=false,RowHeadersVisible=false,
        AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,BackgroundColor=Color.White,Visible=false
    };

    void RefreshDeliverableSummary(){
        string today=Store.Q(Today);
        summaryDeliverables.DataSource=db.Run("SELECT p.name 프로젝트,\'산출물\' 유형,d.title 산출물,d.stage 단계,d.target 목표제출일,CASE WHEN d.target<"+today+" THEN '지연' WHEN d.target="+today+" THEN '오늘 마감' ELSE '마감 예정' END 마감 FROM deliverable d JOIN project p ON p.id=d.p WHERE "+Filter("p.id")+" AND d.archived=0 AND d.status<>'제출 완료' AND "+DueWithinWindow("d.target")+" ORDER BY d.target,d.id");
        summaryDeliverables.Visible=summaryDeliverables.Rows.Count>0;
    }

    void ShowDeliverables(){
        Cmd("산출물 추가",()=>EditDeliverable(false),HasProject);
        More("산출물 수정",()=>EditDeliverable(true),HasRow);
        More("산출물 삭제",RemoveDeliverable,HasRow);More("삭제한 산출물 복원",()=>RestoreRecord(true));
        grid.DataSource=db.Run("SELECT d.id ID,p.name 프로젝트,d.title 산출물,d.stage 단계,d.scope 조립체,d.target 목표제출일,d.status 상태,CASE WHEN d.target<"+Store.Q(Today)+" AND d.status<>'제출 완료' THEN '지연' ELSE '' END 지연 FROM deliverable d JOIN project p ON p.id=d.p WHERE "+Filter("p.id")+" AND d.archived=0 ORDER BY d.target,d.id");
        if(grid.Columns.Contains("ID"))grid.Columns["ID"].Visible=false;UpdateEmptyHint();
    }

    void EditDeliverable(bool existing){
        string id=existing?Store.Q(Selected()):null;
        DataRow row=existing?db.Run("SELECT * FROM deliverable WHERE id="+id).Rows[0]:null;
        string p=existing?row["p"].ToString():Pid();
        if(p==null)return;
        string[] keys={"제목","단계","조립체","목표 제출 날짜","상태"};
        string[] columns={"title","stage","scope","target","status"};
        var choices=new Dictionary<string,string[]>{{"단계",new[]{"SRR","PDR","CDR","TRR","기타"}},{"상태",new[]{"예정","작성 중","검토 중","제출 완료"}}};
        var input=Ask("산출물 "+(existing?"수정":"등록"),keys,existing?columns.Select(c=>row[c].ToString()).ToArray():new[]{"","기타","",Today,"예정"},choices);
        if(input==null)return;
        string[] values=keys.Select(k=>Store.Q(input[k])).ToArray();
        if(existing)db.Run("UPDATE deliverable SET "+String.Join(",",columns.Select((c,i)=>c+"="+values[i]))+" WHERE id="+id);
        else db.Run("INSERT INTO deliverable(p,"+String.Join(",",columns)+") VALUES("+Store.Q(p)+","+String.Join(",",values)+")");
        RefreshView();
    }

    void RemoveDeliverable(){
        string id=Store.Q(Selected());
        if(ConfirmRemoval("선택한 산출물과 목표 제출일을 삭제할까요?")){
            SetArchived("deliverable",id,true);
            RefreshView();
        }
    }

    static string DueWithinWindow(string column){
        return column+"<>'' AND "+column+"<="+Store.Q(DateTime.Today.AddDays(7).ToString("yyyy-MM-dd"));
    }

    void SetArchived(string table,string quotedId,bool archived){
        db.Run("UPDATE "+table+" SET archived="+(archived?"1":"0")+" WHERE id="+quotedId);
    }

    string[] RestoreOptions(bool deliverable){
        string table=deliverable?"deliverable":"item";
        string kinds=deliverable||Tab=="종합"?"":" AND r.kind="+Store.Q(Tab);
        string label=deliverable?"":"r.kind||' / '||";
        return Options("SELECT r.id||' · '||p.name||' / '||"+label+"r.title FROM "+table+" r JOIN project p ON p.id=r.p WHERE r.archived=1 AND "+Filter("p.id")+kinds+" ORDER BY r.id DESC");
    }

    void RestoreRecord(bool deliverable){
        string table=deliverable?"deliverable":"item";
        string id=Pick("복원할 "+(deliverable?"산출물":"기록"),RestoreOptions(deliverable));
        if(id==null)return;
        SetArchived(table,Store.Q(id),false);
        RefreshView();
    }

    DataTable PredecessorChoices(string p,string current){
        return db.Run("SELECT CAST(id AS TEXT) AS id,title||CASE WHEN archived=1 THEN ' (삭제됨)' ELSE '' END||' (#'||id||')' AS name FROM item WHERE kind='업무' AND p="+Store.Q(p)+" AND id<>"+Store.Q(current??"")+" AND (archived=0 OR id=(SELECT predecessor FROM item WHERE id="+Store.Q(current??"")+"))");
    }

    bool ValidPredecessor(string p,string current,string predecessor){
        if(String.IsNullOrEmpty(predecessor))return true;
        if(db.Run("SELECT 1 FROM item WHERE id="+Store.Q(predecessor)+" AND p="+Store.Q(p)+" AND kind='업무'").Rows.Count!=1)return false;
        if(String.IsNullOrEmpty(current))return true;
        return db.Run("WITH RECURSIVE chain(id) AS (SELECT id FROM item WHERE id="+Store.Q(predecessor)+" UNION SELECT item.predecessor FROM item JOIN chain ON item.id=chain.id WHERE item.predecessor IS NOT NULL) SELECT 1 FROM chain WHERE id="+Store.Q(current)).Rows.Count==0;
    }

    void ShowRecordDetails(string details){
        using(var form=new Form{Text="기록 상세",Size=new Size(760,550),StartPosition=FormStartPosition.CenterParent,Font=Font}){
            var body=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Text=details.Replace("\n","\r\n")};
            var close=new Button{Text="닫기",Dock=DockStyle.Bottom,Height=36,DialogResult=DialogResult.Cancel};
            form.Controls.Add(body);form.Controls.Add(close);form.CancelButton=close;
            form.Shown+=(sender,args)=>{body.SelectionStart=0;close.Focus();};
            form.ShowDialog(this);
        }
    }

    static FileStream LockSession(string dir){
        try{return new FileStream(Path.Combine(dir,"data","session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException error){
            int code=error.HResult&0xffff;
            if(code==32||code==33)throw new InputNotice("이 폴더의 업무수첩이 이미 열려 있습니다. 기존 창을 사용하거나 닫은 뒤 다시 실행해 주세요.");
            throw;
        }
    }
}
