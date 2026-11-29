using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

partial class Book {
    const string AppVersion="1.6.0";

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
        EnsureColumn("item","review_needed","INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("item","predecessor","INTEGER REFERENCES item(id)");
        db.Run("CREATE TABLE IF NOT EXISTS deliverable(id INTEGER PRIMARY KEY,p INTEGER NOT NULL REFERENCES project(id),title TEXT NOT NULL,stage TEXT NOT NULL,scope TEXT NOT NULL,target TEXT NOT NULL,status TEXT NOT NULL)");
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
            db.Run("UPDATE project SET archived=1 WHERE id="+key);
        }else{
            var entry=Ask("프로젝트 이름 변경",new[]{"프로젝트명"},new[]{name});
            if(entry==null)return;
            db.Run("UPDATE project SET name="+Store.Q(entry["프로젝트명"])+" WHERE id="+key);
        }
        LoadProjects();RefreshView();
    }

    void RemoveItem(){
        string id=Store.Q(Selected());
        string name=db.Run("SELECT title FROM item WHERE id="+id).Rows[0][0].ToString();
        if(!ConfirmRemoval("‘"+name+"’ 기록과 변경 이력을 삭제할까요? 첨부·참고자료 연결을 해제하고, 이 기록을 선행 작업으로 지정한 업무의 연결도 해제합니다. 파일은 보관됩니다."))return;
        db.Transaction(()=>{
            db.Run("DELETE FROM link WHERE i="+id);
            db.Run("DELETE FROM ref_link WHERE i="+id);
            db.Run("DELETE FROM history WHERE i="+id);
            db.Run("UPDATE item SET predecessor=NULL WHERE predecessor="+id);
            db.Run("DELETE FROM item WHERE id="+id);
        });
        RefreshView();
    }

    void ManageFile(bool library,bool remove){
        var entry=library?RefRow():Version();
        string name=entry[library?"title":"name"].ToString(),doc=Store.Q(entry["d"].ToString());
        if(remove){
            string id=Store.Q(entry["id"].ToString());
            string versions=library?"ref_ver":"ver",links=library?"ref_link":"link";
            bool reservation=!library&&entry["ready"].ToString()=="0";
            if(!ConfirmRemoval("‘"+name+"’의 선택한 "+(reservation?"ZIP 예약":"버전")+"을 삭제할까요? 연결을 해제하고 목록에서 숨깁니다. 저장된 파일은 보관됩니다."))return;
            db.Transaction(()=>{
                db.Run("DELETE FROM "+links+" WHERE v="+id);
                db.Run("UPDATE "+versions+" SET archived=1 WHERE id="+id);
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

    void ShowDeliverables(){
        Cmd("산출물 추가",()=>EditDeliverable(false),HasProject);
        Cmd("산출물 수정",()=>EditDeliverable(true),HasRow);
        Cmd("산출물 삭제",RemoveDeliverable,HasRow);
        grid.DataSource=db.Run("SELECT d.id ID,p.name 프로젝트,d.title 산출물,d.stage 단계,d.scope 조립체,d.target 목표제출일,d.status 상태,CASE WHEN d.target<"+Store.Q(Today)+" AND d.status<>'제출 완료' THEN '지연' ELSE '' END 지연 FROM deliverable d JOIN project p ON p.id=d.p WHERE "+Filter("p.id")+" ORDER BY d.target,d.id");
        if(grid.Columns.Contains("ID"))grid.Columns["ID"].Visible=false;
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
            db.Run("DELETE FROM deliverable WHERE id="+id);
            RefreshView();
        }
    }

    DataTable PredecessorChoices(string p,string current){
        return db.Run("SELECT '' id,'없음' name UNION ALL SELECT CAST(id AS TEXT),title||' (#'||id||')' FROM item WHERE kind='업무' AND p="+Store.Q(p)+" AND id<>"+Store.Q(current??""));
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
