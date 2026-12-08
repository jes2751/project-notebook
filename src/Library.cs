using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;

partial class Book {
    const string RefLabel="d.title||' · '||printf('V%03d',v.n)||case when v.rev='' then '' else ' · '||v.rev end";
    string libQuery="";
    void InitLibrary(){
        db.Run("create table if not exists ref_doc(id integer primary key,title text not null,category text,number text,publisher text,tags text); create table if not exists ref_ver(id integer primary key,d integer not null references ref_doc(id),n integer not null,rev text,issued text,stamp text,path text not null unique,unique(d,n)); create table if not exists ref_link(v integer not null references ref_ver(id),i integer not null references item(id),primary key(v,i));");
    }
    void ShowLibrary(){
        Cmd("자료 추가",()=>AddReference(false));More("선택 자료에 새 판 추가",()=>AddReference(true),HasRow);
        var box=new TextBox{Width=170,Text=libQuery};commands.Controls.Add(box);
        Action search=()=>{libQuery=box.Text.Trim();LibraryRows();};Cmd("검색",search);
        box.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;Guard(search);}};
        Cmd("전체 보기",()=>{box.Text="";search();});More("상세·사용처",LibraryDetails,HasRow);More("종류 변경",()=>ChangeType(true),HasRow);More("이름 변경",()=>ManageFile(true,false),HasRow);More("버전 삭제",()=>ManageFile(true,true),HasRow);More("삭제한 자료 복원",()=>RestoreFile(true));More("파일 위치",LibraryFile,HasRow);
        LibraryRows();
    }
    void LibraryRows(){
        grid.DataSource=FileList("select v.id ID,d.title 자료명,d.category 문서종류,v.path 파일형식,d.number 문서번호,d.publisher 발행처,printf('V%03d',v.n) 등록순번,v.rev 공식개정,v.issued 발행일,d.tags 태그,v.stamp 등록일시 from ref_ver v join ref_doc d on d.id=v.d where v.archived=0 and instr(lower(d.title||' '||d.number||' '||d.tags||' '||d.publisher||' '||d.category||' '||v.rev),lower("+Store.Q(libQuery)+"))>0 order by d.title,d.id,v.n desc");
        if(grid.Columns.Contains("ID"))grid.Columns["ID"].Visible=false;UpdateEmptyHint();
    }
    DataRow RefRow(){return db.Run("select v.*,d.title from ref_ver v join ref_doc d on v.d=d.id where v.id="+Selected()).Rows[0];}
    void AddReference(bool revision,string source=null,string caption=null){
        string doc=revision?RefRow()["d"].ToString():null;var fields=revision?new[]{"공식 개정","발행일 (선택)"}:new[]{"자료명","분류","문서번호","발행처","태그","공식 개정","발행일 (선택)"};
        var categories=DocTypes;
        var a=Ask(revision?"선택한 자료의 새 판 등록":(caption??"공통 설계 자료 등록"),fields,fields.Select(k=>k=="분류"?categories[0]:k=="자료명"&&source!=null?Path.GetFileNameWithoutExtension(source):"").ToArray(),new Dictionary<string,string[]>{{"분류",categories}});
        if(a==null)return;if(!revision){Need(a["자료명"]);if(db.Run("select 1 from ref_doc where title="+Store.Q(a["자료명"])+" collate nocase").Rows.Count>0)throw new InputNotice("같은 이름의 자료가 있습니다. 새 버전이라면 기존 자료를 선택하고 새 판을 추가하세요.");}
        using(var dialog=new OpenFileDialog{Title="보관할 파일 선택"}){
            if(source==null){if(dialog.ShowDialog()!=DialogResult.OK)return;source=dialog.FileName;}
            string created=null;db.Run("begin immediate");
            try{
                if(!revision){
                    db.Run("insert into ref_doc(title,category,number,publisher,tags) values("+String.Join(",",fields.Take(5).Select(k=>Store.Q(a[k])))+")");
                    doc=db.Run("select last_insert_rowid()").Rows[0][0].ToString();
                }
                int n=Convert.ToInt32(db.Run("select coalesce(max(n),0)+1 from ref_ver where d="+doc).Rows[0][0]);
                string rel=Path.Combine("자료실","R"+doc,"V"+n.ToString("000"),Path.GetFileName(source));
                string dst=Path.Combine(root,rel);Directory.CreateDirectory(Path.GetDirectoryName(dst));
                using(var input=File.OpenRead(source))using(var output=new FileStream(dst,FileMode.CreateNew,FileAccess.Write,FileShare.None)){created=dst;input.CopyTo(output);}
                db.Run("insert into ref_ver(d,n,rev,issued,stamp,path) values("+doc+","+n+","+Store.Q(a["공식 개정"])+","+Store.Q(a["발행일 (선택)"])+","+Store.Q(Stamp)+","+Store.Q(rel)+");commit;");created=null;
            }catch{try{db.Run("rollback");}catch{}if(created!=null)File.Delete(created);throw;}
        }
        libQuery="";RefreshView();
    }
    void LinkLibrary(){
        string item=Selected();string ver=Pick("연결할 참고자료 개정본 선택",Options("select v.id||' · '||"+RefLabel+"||' · '||d.number from ref_ver v join ref_doc d on v.d=d.id where v.archived=0 order by d.title,v.n desc"));
        if(ver==null)return;db.Run("insert or ignore into ref_link values("+ver+","+item+")");ItemDetail();
    }
    void LibraryDetails(){
        var r=RefRow();var refs=Options("select "+ProjectLabel+"||' · '||i.kind||' · '||i.title from ref_link l join item i on i.id=l.i join project p on p.id=i.p where l.v="+r["id"]+" and p.archived=0 and i.archived=0 order by p.name,i.title");
        MessageBox.Show(r["title"]+" · V"+Convert.ToInt32(r["n"]).ToString("000")+" · "+r["rev"]+"\n"+r["path"]+"\n\n사용처\n"+(refs.Length==0?"아직 연결된 기록이 없습니다.":String.Join("\n",refs)),"설계 자료 개정본");
    }
    void LibraryFile(){string path=Path.GetFullPath(Path.Combine(root,RefRow()["path"].ToString()));if(!path.StartsWith(Path.Combine(root,"자료실")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!File.Exists(path))throw new IOException("자료 파일을 찾을 수 없습니다.");Folder(Path.GetDirectoryName(path));}
}
