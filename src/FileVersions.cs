using System;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

partial class Book {
    const string SubmissionButton="submitVersion";
    const string VersionNumberSql="printf('V%03d',COALESCE(v.version_major,v.n))"
        +"||CASE WHEN v.version_minor>0 THEN '-'||v.version_minor ELSE '' END";
    const string SubmittedVersionNotice="제출한 버전은 수정하거나 삭제할 수 없습니다.";

    void InitFileVersions(){
        EnsureColumn("ver","version_major","INTEGER");
        EnsureColumn("ver","version_minor","INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("ver","submitted_at","TEXT");
        db.Run("CREATE UNIQUE INDEX IF NOT EXISTS document_version_number "
            +"ON ver(d,COALESCE(version_major,n),version_minor);"
            +"CREATE TRIGGER IF NOT EXISTS protect_submitted_version_update BEFORE UPDATE ON ver "
            +"WHEN OLD.submitted_at IS NOT NULL BEGIN SELECT RAISE(ABORT,'Submitted versions are locked'); END;"
            +"CREATE TRIGGER IF NOT EXISTS protect_submitted_version_delete BEFORE DELETE ON ver "
            +"WHEN OLD.submitted_at IS NOT NULL BEGIN SELECT RAISE(ABORT,'Submitted versions are locked'); END;");
    }

    sealed class VersionNumber {
        public readonly int Major,Minor;
        public VersionNumber(int major,int minor){Major=major;Minor=minor;}
        public override string ToString(){return "V"+Major.ToString("000")+(Minor==0?"":"-"+Minor);}
    }

    VersionNumber NextFileVersion(string project,string document,bool small){
        if(document==null)return new VersionNumber(1,0);
        string filter=" WHERE d="+Store.Q(document);
        int major=Convert.ToInt32(db.Run("SELECT COALESCE(MAX(COALESCE(version_major,n)),0) FROM ver"+filter
            +(small?" AND archived=0":"")).Rows[0][0]);
        int minor=0;
        if(small){
            if(major==0)throw new InputNotice("작은 수정은 기존 버전이 있는 문서에 추가할 수 있습니다.");
            minor=Convert.ToInt32(db.Run("SELECT COALESCE(MAX(version_minor),0)+1 FROM ver"+filter
                +" AND COALESCE(version_major,n)="+major).Rows[0][0]);
        }else major++;
        var number=new VersionNumber(major,minor);
        // An old reservation or an interrupted registration may have left a folder on disk.
        while(Directory.Exists(Abs(VersionFolder(project,document,number)))){
            number=small?new VersionNumber(major,++minor):new VersionNumber(++major,0);
        }
        return number;
    }

    static string VersionFolder(string project,string document,VersionNumber number){
        return Path.Combine("attachments","P"+project,"D"+document,number.ToString());
    }

    void AddProjectFile(string source=null,string projectId=null,string record=null,string context=null){
        string project=projectId??Pid();
        if(project==null)return;
        using(var form=new Form{Text=context??"파일 버전 등록",Font=Font,ClientSize=new Size(545,385),
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false}){
            var fields=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,Padding=new Padding(12)};
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,123));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            Action<string,Control> field=(label,control)=>{
                int row=fields.RowCount++;
                fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                fields.Controls.Add(new Label{Text=label,AutoSize=true,Padding=new Padding(0,5,0,0)},0,row);
                control.Dock=DockStyle.Top;
                fields.Controls.Add(control,1,row);
            };
            const string fresh="(새 문서)";
            var documents=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
            documents.Items.Add(fresh);
            var available=db.Run("SELECT id,name FROM doc WHERE p="+Store.Q(project)+" AND archived_name IS NULL ORDER BY name");
            foreach(DataRow document in available.Rows)documents.Items.Add(document["name"].ToString());
            var name=new TextBox{Text=source==null?"":Path.GetFileNameWithoutExtension(source)};
            var categories=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
            categories.Items.AddRange(DocTypes);categories.SelectedIndex=0;
            var small=new CheckBox{Text="작은 수정",AutoSize=true};
            var version=new Label{AutoSize=true,Name="proposedVersion",Padding=new Padding(0,5,0,5)};
            var revision=new TextBox();
            var memo=new TextBox{Multiline=true,Height=75,ScrollBars=ScrollBars.Vertical};
            field("문서 선택",documents);field("새 문서명",name);field("새 문서 종류",categories);
            field("버전 번호",version);field("",small);field("공식 개정",revision);field("변경 메모 (선택)",memo);

            Func<string> selectedDocument=()=>documents.SelectedIndex>0?available.Rows[documents.SelectedIndex-1]["id"].ToString():null;
            Action preview=()=>{
                string document=selectedDocument();
                name.Enabled=categories.Enabled=document==null;
                small.Enabled=document!=null&&db.Run("SELECT 1 FROM ver WHERE archived=0 AND d="+Store.Q(document)+" LIMIT 1").Rows.Count>0;
                if(!small.Enabled)small.Checked=false;
                version.Text=NextFileVersion(project,document,small.Checked).ToString();
            };
            documents.SelectedIndexChanged+=(sender,args)=>Guard(preview);
            small.CheckedChanged+=(sender,args)=>Guard(preview);
            var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=48,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(6)};
            var save=Button(actions,"확인",()=>{
                bool isNew=selectedDocument()==null;
                string documentName=isNew?name.Text.Trim():documents.Text;
                Need(documentName);
                if(isNew&&db.Run("SELECT 1 FROM doc WHERE p="+Store.Q(project)+" AND name="+Store.Q(documentName)+" COLLATE NOCASE").Rows.Count>0)
                    throw new InputNotice("같은 이름의 문서가 있습니다. 새 버전이라면 문서 선택에서 기존 문서를 선택하세요.");
                string file=source;
                if(file==null){
                    using(var dialog=new OpenFileDialog{Title="보관할 파일 선택"}){
                        if(dialog.ShowDialog(form)!=DialogResult.OK)return;
                        file=dialog.FileName;
                    }
                }
                SaveProjectFile(project,documentName,categories.Text,revision.Text.Trim(),memo.Text.Trim(),file,record,small.Checked,version.Text);
                form.DialogResult=DialogResult.OK;
            });
            var cancel=new Button{Text="취소",DialogResult=DialogResult.Cancel,AutoSize=true,Height=31};
            actions.Controls.Add(cancel);
            form.AcceptButton=save;form.CancelButton=cancel;
            form.Controls.Add(fields);form.Controls.Add(actions);
            documents.SelectedIndex=0;
            if(form.ShowDialog(this)==DialogResult.OK)RefreshView();
        }
    }

    void SaveProjectFile(string project,string name,string category,string revision,string memo,string source,string record,
        bool small=false,string expected=null){
        string created=null,folder=null;
        try{
            db.Transaction(()=>{
                db.Run("INSERT OR IGNORE INTO doc(p,name,category) VALUES("+Store.Q(project)+","+Store.Q(name)+","+Store.Q(category)+")");
                string document=db.Run("SELECT id FROM doc WHERE p="+Store.Q(project)+" AND name="+Store.Q(name)).Rows[0][0].ToString();
                var number=NextFileVersion(project,document,small);
                if(expected!=null&&expected!=number.ToString())
                    throw new InputNotice("다음 버전 번호가 변경되었습니다. 파일 등록을 다시 열어 확인하세요.");
                int serial=Convert.ToInt32(db.Run("SELECT COALESCE(MAX(n),0)+1 FROM ver WHERE d="+Store.Q(document)).Rows[0][0]);
                string relative=Path.Combine(VersionFolder(project,document,number),Path.GetFileName(source));
                string destination=Abs(relative);
                folder=Path.GetDirectoryName(destination);
                Directory.CreateDirectory(folder);
                using(var input=File.OpenRead(source))
                using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    created=destination;
                    input.CopyTo(output);
                }
                db.Run("INSERT INTO ver(d,n,path,rev,memo,stamp,size,version_major,version_minor) VALUES("
                    +Store.Q(document)+","+serial+","+Store.Q(relative)+","+Store.Q(revision)+","+Store.Q(memo)+","+Store.Q(Stamp)
                    +","+new FileInfo(destination).Length+","+number.Major+","+number.Minor+")");
                if(record!=null)db.Run("INSERT INTO link(v,i) VALUES(last_insert_rowid(),"+Store.Q(record)+")");
            });
        }catch{
            if(created!=null)File.Delete(created);
            if(folder!=null&&Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
            throw;
        }
    }

    string ProjectFilesSql(){
        return "SELECT v.id ID,p.name 프로젝트,d.name 문서,"+VersionNumberSql+" 버전,"
            +"CASE WHEN v.id=(SELECT x.id FROM ver x WHERE x.d=v.d AND x.archived=0 "
            +"ORDER BY COALESCE(x.version_major,x.n) DESC,x.version_minor DESC LIMIT 1) THEN '최신' ELSE '' END 최신,"
            +"CASE WHEN v.submitted_at IS NULL THEN '' ELSE '제출' END 상태,"
            +"d.category 문서종류,v.path 파일형식,v.rev 개정,v.memo 변경메모,v.stamp 일시,round(v.size/1048576.0,2) MB "
            +"FROM ver v JOIN doc d ON v.d=d.id JOIN project p ON p.id=d.p WHERE "+Filter("p.id")
            +" AND v.archived=0 ORDER BY d.name,COALESCE(v.version_major,v.n) DESC,v.version_minor DESC";
    }

    void AddSubmissionButtons(){
        if(!grid.Columns.Contains("상태"))return;
        var column=new DataGridViewButtonColumn{Name=SubmissionButton,HeaderText="제출 표시",AutoSizeMode=DataGridViewAutoSizeColumnMode.DisplayedCells};
        grid.Columns.Add(column);
        // Keep the action visible beside the version and its status.
        column.DisplayIndex=grid.Columns["상태"].DisplayIndex+1;
        foreach(DataGridViewRow row in grid.Rows)
            row.Cells[SubmissionButton].Value=Convert.ToString(row.Cells["상태"].Value)=="제출"?"제출":"제출 표시";
    }

    void OnSubmissionClick(object sender,DataGridViewCellEventArgs args){
        if(Tab!="파일·버전"||args.RowIndex<0||args.ColumnIndex<0||grid.Columns[args.ColumnIndex].Name!=SubmissionButton)return;
        var row=grid.Rows[args.RowIndex];
        if(Convert.ToString(row.Cells["상태"].Value)=="제출")return;
        string id=Convert.ToString(row.Cells["ID"].Value);
        if(id!=""&&ConfirmRemoval(row.Cells["버전"].Value+" 버전을 제출로 표시할까요? 이후 이 버전은 수정하거나 삭제할 수 없습니다.")){
            Guard(()=>{SubmitFileVersion(id);RefreshView();});
        }
    }

    void SubmitFileVersion(string id){
        db.Run("UPDATE ver SET submitted_at="+Store.Q(Stamp)+" WHERE id="+Store.Q(id)+" AND archived=0 AND submitted_at IS NULL");
    }

    bool CanEditProjectFile(){
        return HasRow()&&Version()["submitted_at"].ToString()=="";
    }

    bool CanEditProjectDocument(){
        return HasRow()&&!DocumentHasSubmission(Version()["d"].ToString());
    }

    bool DocumentHasSubmission(string document){
        return db.Run("SELECT 1 FROM ver WHERE d="+Store.Q(document)+" AND submitted_at IS NOT NULL LIMIT 1").Rows.Count>0;
    }
}
