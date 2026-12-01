using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

class Store : IDisposable {
    IntPtr db;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Callback(IntPtr unused,int count,IntPtr vals,IntPtr names);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)]string path,out IntPtr db);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_exec(IntPtr db,byte[] sql,Callback callback,IntPtr ctx,out IntPtr error);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern void sqlite3_free(IntPtr p);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    static string Utf(IntPtr p){if(p==IntPtr.Zero)return "";int n=0;while(Marshal.ReadByte(p,n)!=0)n++;byte[] b=new byte[n];Marshal.Copy(p,b,0,n);return Encoding.UTF8.GetString(b);}
    public static string Q(string s){return "'"+(s??"").Replace("\0","").Replace("'","''")+"'";}
    public Store(string path,bool initialize=true){if(sqlite3_open16(path,out db)!=0){Dispose();throw new IOException("업무 DB를 열 수 없습니다.");}try{Run("PRAGMA foreign_keys=ON; PRAGMA busy_timeout=4000");if(initialize)Initialize();}catch{Dispose();throw;}}
    public void Initialize(){Run("CREATE TABLE IF NOT EXISTS project(id INTEGER PRIMARY KEY,name TEXT NOT NULL UNIQUE); CREATE TABLE IF NOT EXISTS item(id INTEGER PRIMARY KEY,p INTEGER NOT NULL REFERENCES project(id),kind TEXT NOT NULL,title TEXT NOT NULL,stage TEXT,start TEXT,due TEXT,status TEXT,note TEXT,scope TEXT,owner TEXT,priority TEXT); CREATE TABLE IF NOT EXISTS doc(id INTEGER PRIMARY KEY,p INTEGER NOT NULL REFERENCES project(id),name TEXT NOT NULL,UNIQUE(p,name)); CREATE TABLE IF NOT EXISTS ver(id INTEGER PRIMARY KEY,d INTEGER NOT NULL REFERENCES doc(id),n INTEGER NOT NULL,path TEXT NOT NULL UNIQUE,rev TEXT,memo TEXT,stamp TEXT,ready INTEGER DEFAULT 0,size INTEGER DEFAULT 0,UNIQUE(d,n)); CREATE TABLE IF NOT EXISTS link(v INTEGER REFERENCES ver(id),i INTEGER REFERENCES item(id),PRIMARY KEY(v,i)); CREATE TABLE IF NOT EXISTS history(i INTEGER REFERENCES item(id),stamp TEXT,change TEXT);");}
    public DataTable Run(string sql){if(db==IntPtr.Zero)throw new IOException("업무 DB가 닫혔습니다. 프로그램을 다시 열어 주세요.");var t=new DataTable();Callback cb=delegate(IntPtr _,int n,IntPtr vals,IntPtr names){if(t.Columns.Count==0)for(int i=0;i<n;i++)t.Columns.Add(Utf(Marshal.ReadIntPtr(names,i*IntPtr.Size)));var row=t.NewRow();for(int i=0;i<n;i++)row[i]=Utf(Marshal.ReadIntPtr(vals,i*IntPtr.Size));t.Rows.Add(row);return 0;};IntPtr err;if(sqlite3_exec(db,Encoding.UTF8.GetBytes(sql+"\0"),cb,IntPtr.Zero,out err)!=0){string m=Utf(err);sqlite3_free(err);throw new Exception(m);}return t;}
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_backup_init(IntPtr target, string targetSchema, IntPtr source, string sourceSchema);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_backup_step(IntPtr backup, int pages);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_backup_finish(IntPtr backup);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_get_autocommit(IntPtr connection);

    public void Transaction(Action write){
        Run("BEGIN IMMEDIATE");
        try{
            write();
            Run("COMMIT");
        }catch(Exception saveError){
            try{
                if(sqlite3_get_autocommit(db)==0)Run("ROLLBACK");
            }catch(Exception rollbackError){
                Dispose();
                throw new AggregateException("저장 취소에 실패했습니다. 프로그램을 닫고 다시 열어 주세요.",saveError,rollbackError);
            }
            throw;
        }
    }

    public void Snapshot(string path){
        if(db==IntPtr.Zero)throw new IOException("업무 DB가 닫혀 있어 백업할 수 없습니다.");
        IntPtr target;
        int open=sqlite3_open16(path,out target);
        try{
            if(open!=0)throw new IOException("백업 DB를 열 수 없습니다. SQLite 오류 "+open);
            IntPtr backup=sqlite3_backup_init(target,"main",db,"main");
            if(backup==IntPtr.Zero)throw new IOException("SQLite 백업 초기화에 실패했습니다.");
            int step;
            int finish;
            try{step=sqlite3_backup_step(backup,-1);}
            finally{finish=sqlite3_backup_finish(backup);}
            if(step!=101||finish!=0)throw new IOException("SQLite 백업에 실패했습니다. 코드 "+step+" / "+finish);
        }finally{if(target!=IntPtr.Zero)sqlite3_close(target);}
    }

    public void Dispose(){if(db!=IntPtr.Zero){sqlite3_close(db);db=IntPtr.Zero;}}
}
partial class Book : Form {
    readonly Store db; readonly string root; ComboBox projects=new ComboBox(); TabControl tabs=new TabControl(); DataGridView grid=new DataGridView(); FlowLayoutPanel commands=new FlowLayoutPanel(); Panel timeline=new Panel(); DateTime anchor=DateTime.Today;int span=30; bool refreshing, ready;
    string Tab {get{var page=tabs.SelectedTab;if(page==null||page.Text=="오늘")return "종합";
        if(page.Text=="일정")return scheduleView;
        if(page.Text=="기록")return recordView;
        if(page.Text=="자료")return fileView;
        return page.Text;}} string Project {get{return projects.SelectedValue==null?"0":projects.SelectedValue.ToString();}} string Filter(string col){return "p.archived=0"+(Project=="0"?"":" AND "+col+"="+Store.Q(Project));}
    static string Today {get{return DateTime.Today.ToString("yyyy-MM-dd");}}static string Stamp {get{return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");}}
    class InputNotice:Exception{public InputNotice(string text):base(text){}}
    static void Guard(Action a){try{a();}catch(InputNotice e){MessageBox.Show(e.Message,"입력 안내");}catch(Exception e){string message=e.Message;try{string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"data","error.log");File.AppendAllText(path,DateTime.Now.ToString("s")+" v"+AppVersion+" "+e.ToString()+Environment.NewLine,Encoding.UTF8);message+="\n\n오류 기록: "+path;}catch(IOException){}catch(UnauthorizedAccessException){}MessageBox.Show(message,"업무수첩",MessageBoxButtons.OK,MessageBoxIcon.Information);}}
    public Book(string dir){root=dir;Directory.CreateDirectory(Path.Combine(root,"data"));string path=Path.Combine(root,"data","workbook.db");bool existing=File.Exists(path)&&new FileInfo(path).Length>0;db=new Store(path,false);try{InitializeNotebook(existing);}catch{db.Dispose();throw;}Text="프로젝트 업무수첩 "+AppVersion;Size=new Size(1210,760);MinimumSize=new Size(580,420);AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;Font=new Font("Malgun Gothic",10);StartPosition=FormStartPosition.CenterScreen;
        var top=new FlowLayoutPanel{Dock=DockStyle.Top,Height=54,Padding=new Padding(8),BackColor=Color.FromArgb(219,236,231)};top.Controls.Add(new Label{Text="프로젝트",AutoSize=true,Padding=new Padding(0,5,0,0)});projects.Width=265;projects.DropDownStyle=ComboBoxStyle.DropDownList;top.Controls.Add(projects);Button(top,"프로젝트 추가",NewProject);tabs.Dock=DockStyle.Top;tabs.Height=36;foreach(var n in new[]{"오늘","일정","기록","산출물","자료"})tabs.TabPages.Add(n);commands.Dock=DockStyle.Top;commands.Height=75;commands.AutoScroll=true;grid.Dock=DockStyle.Fill;grid.ReadOnly=true;grid.AllowUserToAddRows=false;grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;grid.MultiSelect=false;grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.DisplayedCells;grid.BackgroundColor=Color.White;grid.RowHeadersVisible=false;grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(242,247,248);timeline.Dock=DockStyle.Fill;timeline.AutoScroll=true;ConfigureScreen();ConfigureToday(top);InstallFileDrop(grid);InstallFileDrop(todayDiary);InstallFileDrop(referenceGrid);projects.SelectedIndexChanged+=(a,b)=>{if(!refreshing)Guard(RefreshView);};tabs.SelectedIndexChanged+=(a,b)=>Guard(RefreshView);grid.SelectionChanged+=(a,b)=>UpdateCommands();grid.DataBindingComplete+=(a,b)=>UpdateCommands();grid.RowTemplate.Height=30;grid.KeyDown+=(sender,e)=>{if(e.KeyCode==Keys.Enter&&HasRow()&&Tab!="설계 자료실"&&Tab!="파일·버전"){e.Handled=true;e.SuppressKeyPress=true;Guard(()=>{if(Tab=="산출물")EditDeliverable(true);else EditItem(true);});}};grid.CellDoubleClick+=(a,b)=>{if(b.RowIndex>=0)Guard(()=>{if(Tab=="설계 자료실")LibraryDetails();else if(Tab=="파일·버전")Details();else if(Tab=="산출물")EditDeliverable(true);else EditItem(true);});};FormClosing+=(a,b)=>{if(ready)Guard(DailyBackup);ready=false;};FormClosed+=(a,b)=>db.Dispose();Shown+=(a,b)=>Guard(()=>{LoadProjects();tabs.SelectedIndex=0;ready=true;RefreshView();});}
    const int BackupLimit=7;

    void DailyBackup(){
        string[] missing;
        string cleanup;
        string archive=WriteBackup(out missing,out cleanup);
        if(missing.Length>0||cleanup!=""){
            string report=missing.Length==0?"":"\n누락된 파일 "+missing.Length+"개는 ZIP의 '누락 파일.txt'에서 확인할 수 있습니다.";
            MessageBox.Show(this,"백업을 저장했습니다.\n"+archive+report+cleanup,"백업 안내");
        }
    }
    string WriteBackup(out string[] missingFiles,out string cleanup){
        string folder=Path.Combine(root,"backups");
        Directory.CreateDirectory(folder);
        string archive=Path.Combine(folder,"project-notebook-"+Today+".zip");
        string temp=Path.Combine(folder,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var missing=new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try{
            string snapshot=Path.Combine(temp,"workbook.db"), pending=Path.Combine(temp,"backup.zip");
            EnsureBackupSpace();
            db.Snapshot(snapshot);
            foreach(DataRow document in db.Run("select path from ver where ready=1 union select path from ref_ver").Rows){
                string stored=document[0].ToString();
                if(!File.Exists(Path.Combine(root,stored)))missing.Add(stored);
            }
            using(var file=new FileStream(pending,FileMode.CreateNew))
            using(var zip=new ZipArchive(file,ZipArchiveMode.Create)){
                AddBackupFile(zip,snapshot,"data/workbook.db");
                foreach(string name in new[]{"attachments","자료실"}){
                    string source=Path.Combine(root,name);
                    if(!Directory.Exists(source))continue;
                    foreach(string path in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories)){
                        string relative=name+"/"+path.Substring(source.Length+1).Replace('\\','/');
                        if(!AddBackupFile(zip,path,relative,true))missing.Add(relative);
                    }
                }
                if(missing.Count>0){
                    using(var report=new StreamWriter(zip.CreateEntry("누락 파일.txt").Open(),Encoding.UTF8)){
                        foreach(string path in missing)report.WriteLine(path);
                    }
                }
            }
            if(File.Exists(archive))File.Replace(pending,archive,null);else File.Move(pending,archive);
        }catch(Exception e){
            throw new IOException("자동 백업에 실패했습니다. "+e.Message,e);
        }finally{
            try{Directory.Delete(temp,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        cleanup="";
        try{
            var names=new System.Text.RegularExpressions.Regex(@"^project-notebook-(\d{4}-\d{2}-\d{2})(?:-\d{9}-[a-f0-9]{8})?\.zip$");
            var dates=new DirectoryInfo(folder).EnumerateFiles("project-notebook-*.zip")
                .Where(f=>names.IsMatch(f.Name)).GroupBy(f=>names.Match(f.Name).Groups[1].Value)
                .OrderByDescending(group=>group.Key).ToArray();
            var keepDates=dates.Take(BackupLimit).ToArray();
            foreach(var group in keepDates){
                var ordered=group.OrderByDescending(f=>f.FullName==archive).ThenByDescending(f=>f.LastWriteTimeUtc).ToArray();
                foreach(var old in ordered.Skip(1))old.Delete();
            }
            foreach(var group in dates.Except(keepDates))foreach(var old in group)old.Delete();
        }catch(Exception e){cleanup="\n이전 백업을 정리하지 못했습니다. "+e.Message;}
        missingFiles=missing.ToArray();
        return archive;
    }

    long BackupBytes(){
        long database=new FileInfo(Path.Combine(root,"data","workbook.db")).Length;
        string wal=Path.Combine(root,"data","workbook.db-wal");
        if(File.Exists(wal))database+=new FileInfo(wal).Length;
        long bytes=2*database+1024*1024;
        foreach(string folder in new[]{"attachments","자료실"}){
            string path=Path.Combine(root,folder);if(!Directory.Exists(path))continue;
            foreach(string file in Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories)){
                try{bytes+=new FileInfo(file).Length+1024;}catch(FileNotFoundException){}
            }
        }
        return bytes;
    }
    void EnsureBackupSpace(){
        long bytes=BackupBytes();
        if(new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace<bytes)
            throw new IOException("새 백업을 만들 공간이 부족합니다. 예상 필요 공간 "+BackupSize(bytes)+".");
    }
    static string BackupSize(long bytes){return bytes>=1073741824L?(bytes/1073741824.0).ToString("N2")+" GB":(bytes/1048576.0).ToString("N1")+" MB";}
    void ShowBackupSpace(){
        long bytes=BackupBytes(), free=new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace;
        MessageBox.Show(this,"새 백업과 임시 파일의 예상 필요 공간 "+BackupSize(bytes)+"\n현재 여유 공간 "+BackupSize(free)+"\n최근 7개 백업 날짜의 최신본을 보관합니다.","백업 용량");
    }

    static bool AddBackupFile(ZipArchive zip,string path,string name,bool allowMissing=false){
        FileStream source;
        try{source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);}
        catch(FileNotFoundException){if(allowMissing)return false;throw;}
        catch(DirectoryNotFoundException){if(allowMissing)return false;throw;}
        using(source)
        using(var target=zip.CreateEntry(name,CompressionLevel.NoCompression).Open()){
            source.CopyTo(target);
        }
        return true;
    }

    static void Folder(string path){Process.Start("explorer.exe","\""+path+"\"");}
    static Button Button(Control host,string title,Action action){var b=new Button{Text=title,AutoSize=true,Height=31,FlatStyle=FlatStyle.System};b.Click+=(x,y)=>Guard(action);host.Controls.Add(b);return b;}
    bool HasRow(){return grid.CurrentRow!=null && grid.Columns.Contains("ID") && !String.IsNullOrEmpty(Convert.ToString(grid.CurrentRow.Cells["ID"].Value));}
    bool HasProject(){return projects.Items.Count>1;}
    bool Registered(){return HasRow() && grid.Columns.Contains("상태") && Convert.ToString(grid.CurrentRow.Cells["상태"].Value)=="등록";}
    void Cmd(string title,Action a,Func<bool> enabled=null){var button=Button(commands,title,a);button.Tag=enabled;if(enabled!=null)button.Enabled=enabled();}
    void UpdateCommands(){if(!ready||Disposing||IsDisposed)return;foreach(var b in commands.Controls.OfType<Button>()){var check=b.Tag as Func<bool>;if(check!=null)b.Enabled=check();}}
    bool hasReferences;
    void LoadProjects(){string old=Project;refreshing=true;projects.DisplayMember="name";projects.ValueMember="id";projects.DataSource=db.Run("select '0' id,'전체 프로젝트' name union all select cast(id as text),name from project where archived=0");projects.SelectedValue=old;if(projects.SelectedIndex<0)projects.SelectedIndex=0;refreshing=false;}
    static Dictionary<string,string> Ask(string title,string[] keys,string[] defaults,Dictionary<string,string[]> choices=null){using(var f=new Form{Text=title,Width=555,Height=Math.Min(735,145+keys.Length*54),StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false,Font=new Font("Malgun Gothic",10)}){var flow=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(12)};var controls=new List<Control>();for(int i=0;i<keys.Length;i++){string k=keys[i];flow.Controls.Add(new Label{Text=k,AutoSize=true});Control c;if(choices!=null&&choices.ContainsKey(k)){var box=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};box.Items.AddRange(choices[k]);box.SelectedItem=defaults[i];if(box.SelectedIndex<0&&box.Items.Count>0)box.SelectedIndex=0;c=box;}else if(k.Contains("날짜")||k=="시작일"||k=="마감일"){DateTime dt;var picker=new DateTimePicker{Format=DateTimePickerFormat.Custom,CustomFormat="yyyy-MM-dd"};if(DateTime.TryParse(defaults[i],out dt))picker.Value=dt;c=picker;}else{bool longText=k.Contains("메모")||k.Contains("내용");c=new TextBox{Text=defaults[i],Multiline=longText,Height=longText?80:27,ScrollBars=longText?ScrollBars.Vertical:ScrollBars.None};}c.Width=480;flow.Controls.Add(c);controls.Add(c);}int docIndex=Array.IndexOf(keys,"문서 선택");if(docIndex>=0 && Array.IndexOf(keys,"새 문서 종류")>=0){var select=(ComboBox)controls[docIndex];Action enable=()=>{bool add=select.Text=="(새 문서)";controls[Array.IndexOf(keys,"새 문서명")].Enabled=add;controls[Array.IndexOf(keys,"새 문서 종류")].Enabled=add;};select.SelectedIndexChanged+=(sender,e)=>enable();enable();}var foot=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=46,FlowDirection=FlowDirection.RightToLeft};var ok=new Button{Text="확인"};
    ok.Click+=(sender,args)=>{for(int j=0;j<keys.Length;j++){string key=keys[j];bool required=key=="프로젝트명"||key=="제목"||key=="자료명"||(key=="새 문서명"&&controls[Array.IndexOf(keys,"문서 선택")].Text=="(새 문서)");if(required&&String.IsNullOrWhiteSpace(controls[j].Text)){MessageBox.Show(f,key+"을(를) 입력하세요.","입력 확인");controls[j].Focus();return;}}f.DialogResult=DialogResult.OK;};foot.Controls.Add(ok);foot.Controls.Add(new Button{Text="취소",DialogResult=DialogResult.Cancel});f.Controls.Add(flow);f.Controls.Add(foot);if(f.ShowDialog()!=DialogResult.OK)return null;var result=new Dictionary<string,string>();for(int i=0;i<keys.Length;i++){var c=controls[i];result[keys[i]]=c is DateTimePicker?((DateTimePicker)c).Value.ToString("yyyy-MM-dd"):c.Text.Trim();}return result;}}
    string[] Options(string sql){return db.Run(sql).Rows.Cast<DataRow>().Select(r=>r[0].ToString()).ToArray();}
    string Pick(string title,string[] options){if(options.Length==0){MessageBox.Show(title+"에 사용할 항목을 먼저 등록하세요.","등록 안내");return null;}var r=Ask(title,new[]{"항목"},new[]{options[0]},new Dictionary<string,string[]>{{"항목",options}});return r==null?null:r["항목"].Split(' ')[0];}
    string Pid(){return Project!="0"?Project:Pick("프로젝트 선택",Options("select id||' · '||name from project where archived=0 order by name"));}
    void NewProject(){var a=Ask("프로젝트 추가",new[]{"프로젝트명"},new[]{""});if(a==null)return;Need(a["프로젝트명"]);db.Run("insert into project(name) values("+Store.Q(AvailableName("project","name","archived=0",a["프로젝트명"],"0",false))+")");string pid=db.Run("select last_insert_rowid()").Rows[0][0].ToString();LoadProjects();projects.SelectedValue=pid;RefreshView();}
    static void Need(string value){if(String.IsNullOrWhiteSpace(value))throw new InputNotice("필수 항목을 입력하세요.");}
    string Selected(){var row=grid.CurrentRow;if(row==null||!grid.Columns.Contains("ID")||row.Cells["ID"].Value==null||row.Cells["ID"].Value==DBNull.Value)throw new InputNotice("목록에서 항목을 먼저 선택하세요.");return row.Cells["ID"].Value.ToString();}
    void RefreshView(){if(!ready||IsDisposed||Disposing)return;commands.Controls.Clear();ShowTodayLayout();BuildViewMenu();RefreshReferenceNotes();summaryDeliverables.Visible=Tab=="종합";if(summaryDeliverables.Visible)RefreshDeliverableSummary();hasReferences=db.Run("select 1 from ref_ver where archived=0 limit 1").Rows.Count>0;bool g=Tab=="간트";timeline.Visible=g;grid.Visible=!g;if(g){Cmd("일정 추가",()=>EditItem(false),HasProject);Cmd("이전",()=>{anchor=anchor.AddDays(-span);RefreshView();});Cmd("오늘",()=>{anchor=DateTime.Today;RefreshView();});Cmd("다음",()=>{anchor=anchor.AddDays(span);RefreshView();});Cmd(span==30?"주간 보기":"30일 보기",()=>{span=span==30?7:30;RefreshView();});DrawChart();FinishView();return;}
    if(Tab=="설계 자료실"){ShowLibrary();FinishView();return;}if(Tab=="산출물"){ShowDeliverables();FinishView();return;}string sql;if(Tab=="파일·버전"){Cmd("파일 추가",()=>Reserve(false),HasProject);Cmd("Pack and Go 경로 복사",()=>Reserve(true),HasProject);Cmd("Pack and Go 등록",Finish,()=>HasRow()&&!Registered());More("종류 변경",()=>ChangeType(false),HasRow);More("이름 변경",()=>ManageFile(false,false),HasRow);More("버전·예약 삭제",()=>ManageFile(false,true),HasRow);More("삭제한 버전 복원",()=>RestoreFile(false),HasProject);More("경로 복사",()=>CopyPath(),HasRow);More("폴더 열기",()=>Folder(Path.GetDirectoryName(Abs(Version()["path"].ToString()))),HasRow);More("기록에 연결",Link,Registered);More("버전 상세",Details,HasRow);More("사본 꺼내기",Extract,Registered);
    sql="select v.id ID,p.name 프로젝트,d.name 문서,d.category 문서종류,v.path 파일형식,printf('V%03d',v.n) 버전,v.rev 개정,case v.ready when 1 then '등록' else '예약' end 상태,v.memo 변경메모,v.stamp 일시,round(v.size/1048576.0,2) MB from ver v join doc d on v.d=d.id join project p on p.id=d.p where "+Filter("p.id")+" AND v.archived=0 order by v.id desc";}
    else{Cmd(Tab=="종합"?"+ 업무 추가":Tab+" 추가",Tab=="업무일지"?(Action)(()=>OpenDiary(DateTime.Today)):()=>EditItem(false),HasProject);More("선택 기록 편집",()=>EditItem(true),HasRow);More("선택 기록 삭제",RemoveItem,HasRow);More("삭제한 기록 복원",()=>RestoreRecord(false));More("참고자료 연결",LinkLibrary,()=>HasRow()&&hasReferences);More("연결 파일·변경 이력",ItemDetail,HasRow);if(Tab=="업무"||Tab=="종합")More("출처 일지 열기",()=>OpenWorkDiary(Selected()),()=>HasRow()&&WorkDiary(Selected())!=null);string where=Filter("p.id")+" AND i.archived=0";if(Tab!="종합")where+=" and i.kind="+Store.Q(Tab);else where+=" AND ((i.kind='업무' AND i.status<>'완료' AND i.participation<>'참고' AND ("+DueWithinWindow("i.due")+" OR i.review_needed=1 OR EXISTS(SELECT 1 FROM diary_bullet b WHERE b.work_id=i.id)))"
        +" OR (i.kind='이슈' AND i.status<>'해결') )";sql="select i.id ID,p.name 프로젝트,i.kind 유형,i.title 제목,case when i.kind=\'업무\' then i.participation else \'\' end 참여구분,case when i.kind=\'업무\' and i.participation<>\'참고\' and i.due<>\'\' and i.due<"+Store.Q(Today)+" and i.status<>\'완료\' then '지연' "+(Tab=="종합"?"when i.kind='업무' and i.participation<>'참고' and i.due="+Store.Q(Today)+" then '오늘 마감' when i.kind='업무' and i.participation<>'참고' and "+DueWithinWindow("i.due")+" then '마감 예정' ":"")+"else '' "+"end 마감,case when i.review_needed=1 then \'확인 필요\' else \'\' end 확인,coalesce(pre.title||case pre.archived when 1 then ' (삭제됨)' else '' end,'') 선행작업,i.stage 단계,i.scope 조립체_산출물,i.start 시작일,i.due 마감일,i.status 상태,i.priority 우선순위,i.owner 담당,i.note 내용 from item i join project p on p.id=i.p left join item pre on pre.id=i.predecessor where "+where+(Tab=="종합"?TodayTaskOrder():" order by i.due,i.id desc");}
    grid.DataSource=Tab=="파일·버전"?FileList(sql):db.Run(sql);if(grid.Columns.Contains("ID"))grid.Columns["ID"].Visible=false;FinishView();}
    void EditItem(bool existing,string requestedKind=null,string selectedId=null){string key=existing?(selectedId??Selected()):null;DataRow r=existing?db.Run("select * from item where id="+key).Rows[0]:null;string p=existing?r["p"].ToString():Project;if(p==null)return;string k=existing?r["kind"].ToString():(requestedKind??(Tab=="종합"||Tab=="간트"?"업무":Tab));string[] keys={"제목","단계","조립체 / 산출물","시작일","마감일","상태","담당","우선순위","내용 / 다음 조치","확인 필요","선행 작업","참여 구분"};string[] cols={"title","stage","scope","start","due","status","owner","priority","note","review_needed","predecessor","participation"};string[] states=k=="이슈"?new[]{"미해결","조치 중","해결"}:k=="업무일지"?new[]{"기록"}:new[]{"예정","진행 중","보류","완료"};var a=TaskForm(k,existing,ref p,key,keys,existing?cols.Select(c=>r[c].ToString()).ToArray():new[]{"","기타","",Today,Today,states[0],"","보통","","0","","담당"},states);if(a==null)return;Need(a["제목"]);if(a["마감일"]!=""&&String.CompareOrdinal(a["시작일"],a["마감일"])>0)throw new Exception("마감일을 시작일 이후로 지정하세요.");string[] vals=keys.Select(x=>x=="선행 작업"&&a[x]==""?"NULL":Store.Q(a[x])).ToArray();if(existing){string change=String.Join(" / ",Enumerable.Range(0,keys.Length).Where(i=>r[cols[i]].ToString()!=a[keys[i]]).Select(i=>keys[i]+": "+r[cols[i]]+" → "+a[keys[i]]));if(change!="")db.Transaction(()=>{
            db.Run("update item set "+String.Join(",",cols.Select((c,i)=>c+"="+vals[i]))+" where id="+key);
            db.Run("insert into history values("+key+","+Store.Q(Stamp)+","+Store.Q(change)+")");
        });}else db.Run("insert into item(p,kind,"+String.Join(",",cols)+") values("+p+","+Store.Q(k)+","+String.Join(",",vals)+")");RefreshView();}
    DataTable GanttRows(){return db.Run("select p.name,i.title,i.start,i.due,i.status,i.stage,i.review_needed,i.participation from item i join project p on p.id=i.p where i.kind='업무' and i.archived=0 and "+Filter("p.id")+" and i.due<>'' and i.due>="+Store.Q(anchor.ToString("yyyy-MM-dd"))+" and i.start<="+Store.Q(anchor.AddDays(span-1).ToString("yyyy-MM-dd"))+" order by p.name,i.start");}
    void DrawChart(){foreach(Control c in timeline.Controls.Cast<Control>().ToArray())c.Dispose();var rows=GanttRows();timeline.Tag=rows.Rows.Count;int left=310,cell=span==7?95:32;var canvas=new Panel{BackColor=Color.White,Width=left+cell*span+25,Height=85+rows.Rows.Count*38,Location=new Point(0,0)};timeline.Controls.Add(canvas);canvas.Paint+=(s,e)=>{var g=e.Graphics;g.DrawString(anchor.ToString("yyyy.MM.dd")+" ~ "+anchor.AddDays(span-1).ToString("yyyy.MM.dd"),Font,Brushes.Black,5,5);for(int i=0;i<span;i++){int x=left+i*cell;g.DrawString(anchor.AddDays(i).Day.ToString(),Font,Brushes.DimGray,x,30);g.DrawLine(Pens.Gainsboro,x,52,x,canvas.Height);}int y=58;foreach(DataRow r in rows.Rows){bool late=(string)r[7]!="참고"&&(string)r[4]!="완료"&&String.CompareOrdinal((string)r[3],Today)<0;
        bool review=(string)r[6]=="1";
        g.DrawString("["+r[7]+"] "+r[0]+" / "+r[5]+" / "+r[1],Font,Brushes.Black,new RectangleF(4,y,left-9,19));
        if(late)g.DrawString("지연",Font,Brushes.Firebrick,4,y+18);
        if(review){g.FillRectangle(Brushes.Khaki,52,y+18,80,19);g.DrawString("확인 필요",Font,Brushes.Black,52,y+18);}int a=Math.Max(0,(DateTime.Parse((string)r[2])-anchor).Days),b=Math.Min(span-1,(DateTime.Parse((string)r[3])-anchor).Days);g.FillRectangle((string)r[4]=="완료"?Brushes.Gray:late?Brushes.IndianRed:Brushes.RoyalBlue,left+a*cell,y+4,(b-a+1)*cell-2,18);y+=38;}int t=(DateTime.Today-anchor).Days;if(t>=0&&t<span)g.DrawLine(Pens.DarkOrange,left+t*cell,49,left+t*cell,canvas.Height);};}
    string Abs(string rel){string full=Path.GetFullPath(Path.Combine(root,rel));if(!full.StartsWith(Path.Combine(root,"attachments")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("보관 경로 오류");return full;}
    DataRow Version(){return db.Run("select v.*,d.name,d.p from ver v join doc d on d.id=v.d where v.id="+Selected()).Rows[0];}
    static readonly string[] DocTypes={"미분류","도면","CAD 모델·패키지","요구조건서","인터페이스 문서","설계보고서","열해석 보고서","구조해석 보고서","시험계획서","시험절차서","시험결과서","부품·재료 목록","규격·표준","부품 데이터시트","설계 가이드","시험·해석 자료","사내 양식","회의록","사진","기타"};
    DataTable FileList(string sql){
        var data=db.Run(sql);
        if(data.Columns.Contains("파일형식"))foreach(DataRow row in data.Rows){
            string ext=Path.GetExtension(Convert.ToString(row["파일형식"])).TrimStart('.');
            row["파일형식"]=ext.Length==0?"확장자 없음":ext.ToUpperInvariant();
        }
        return data;
    }
    void ChangeType(bool library){
        var entry=library?RefRow():Version();string table=library?"ref_doc":"doc";string id=Store.Q(entry["d"].ToString());
        string current=db.Run("select category from "+table+" where id="+id).Rows[0][0].ToString();
        var choice=Ask("문서 종류 변경 · 모든 버전에 적용",new[]{"문서 종류"},new[]{current},new Dictionary<string,string[]>{{"문서 종류",DocTypes}});
        if(choice==null)return;db.Run("update "+table+" set category="+Store.Q(choice["문서 종류"])+" where id="+id);RefreshView();
    }
    void Reserve(bool zip,string source=null,string projectId=null,string record=null,string context=null){string p=projectId??Pid();if(p==null)return;string[] docs=Options("select name from doc where p="+p+" and archived_name is null order by name");string newDoc="(새 문서)";string[] choices=new[]{newDoc}.Concat(docs).ToArray();var a=Ask(zip?"Pack and Go 버전 예약" : (context??"파일 버전 등록"),new[]{"문서 선택","새 문서명","새 문서 종류","공식 개정","변경 메모"},new[]{newDoc,source==null?"":Path.GetFileNameWithoutExtension(source),zip?"CAD 모델·패키지":"미분류","",""},new Dictionary<string,string[]>{{"문서 선택",choices},{"새 문서 종류",DocTypes}});if(a==null)return;string name=a["문서 선택"]==newDoc?a["새 문서명"]:a["문서 선택"];Need(name);if(a["문서 선택"]==newDoc && db.Run("select 1 from doc where p="+Store.Q(p)+" and name="+Store.Q(name)+" collate nocase").Rows.Count>0)throw new InputNotice("같은 이름의 문서가 있습니다. 새 버전이라면 문서 선택에서 기존 문서를 선택하세요.");string src=source;if(!zip&&src==null){using(var dlg=new OpenFileDialog()){if(dlg.ShowDialog()!=DialogResult.OK)return;src=dlg.FileName;}}
    string made=null;db.Run("begin immediate");try{db.Run("insert or ignore into doc(p,name,category) values("+p+","+Store.Q(name)+","+Store.Q(a["새 문서 종류"])+")");string d=db.Run("select id from doc where p="+p+" and name="+Store.Q(name)).Rows[0][0].ToString();int n=Convert.ToInt32(db.Run("select coalesce(max(n),0)+1 from ver where d="+d).Rows[0][0]);string ver="V"+n.ToString("000"),rel=Path.Combine("attachments","P"+p,"D"+d,ver,zip?"PackAndGo_"+ver+".zip":Path.GetFileName(src));string path=Abs(rel);Directory.CreateDirectory(Path.GetDirectoryName(path));if(File.Exists(path))throw new IOException("대상 파일이 이미 존재합니다. 보관 폴더를 확인하세요.");if(!zip){using(var input=File.OpenRead(src))using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){made=path;input.CopyTo(output);}}db.Run("insert into ver(d,n,path,rev,memo,stamp,ready,size) values("+d+","+n+","+Store.Q(rel)+","+Store.Q(a["공식 개정"])+","+Store.Q(a["변경 메모"])+","+Store.Q(Stamp)+","+(zip?"0,0":"1,"+new FileInfo(path).Length)+")");if(record!=null)db.Run("insert into link(v,i) values(last_insert_rowid(),"+Store.Q(record)+")");db.Run("commit");made=null;if(zip){RefreshView();Clipboard.SetText(path);MessageBox.Show("1. 예약 경로를 클립보드에 복사했습니다.\n2. SolidWorks에서 파일 → Pack and Go → ZIP으로 저장을 선택하고 경로를 붙여넣으세요. 도면과 참조 모델 목록을 확인한 뒤 저장하세요.\n3. 업무수첩에서 예약 행을 선택하고 ‘Pack and Go 등록’를 누르세요.\n\n"+path);}}catch{try{db.Run("rollback");}catch{}if(made!=null)File.Delete(made);throw;}RefreshView();}
    void InstallFileDrop(DataGridView grid){
        grid.AllowDrop=true;
        grid.DragEnter+=(sender,e)=>{
            bool allowed=ready && Tab!="산출물" && (Tab=="설계 자료실" || HasProject()) && e.Data.GetDataPresent(DataFormats.FileDrop) && (e.AllowedEffect & DragDropEffects.Copy)!=0;
            e.Effect=allowed?DragDropEffects.Copy:DragDropEffects.None;
        };
        grid.DragDrop+=(sender,e)=>Guard(()=>{
            var paths=e.Data.GetData(DataFormats.FileDrop) as string[];if(paths==null)return;
            if(paths.Any(path=>!File.Exists(path))){MessageBox.Show("파일만 선택해 주세요. 폴더는 ZIP으로 묶어 등록할 수 있습니다.");return;}
            bool library=Tab=="설계 자료실";
            var pt=grid.PointToClient(new Point(e.X,e.Y));int hit=grid.HitTest(pt.X,pt.Y).RowIndex;
            string project=null,item=null,destination="설계 자료실";
            if(!library){
                if(Tab!="파일·버전" && hit>=0){
                    item=Convert.ToString(grid.Rows[hit].Cells["ID"].Value);
                    var r=db.Run("select i.p,p.name,i.title from item i join project p on p.id=i.p where i.id="+Store.Q(item)).Rows[0];
                    project=r[0].ToString();destination=r[1]+" / "+r[2];
                }else{
                    project=Pid();if(project==null)return;
                    destination=db.Run("select name from project where id="+Store.Q(project)).Rows[0][0]+" / 프로젝트 파일";
                }
            }
            foreach(string path in paths){
                string caption=destination+" · "+Path.GetFileName(path);
                if(library)AddReference(false,path,caption);
                else Reserve(false,path,project,item,caption);
            }
        });
    }
    void CopyPath(){Clipboard.SetText(Abs(Version()["path"].ToString()));}
    void Finish(){var r=Version();if((string)r["ready"]=="1")throw new Exception("이미 등록된 버전입니다.");string path=Abs((string)r["path"]);if(!File.Exists(path))throw new Exception("예약 경로에 ZIP이 없습니다. 경로 복사 후 Pack and Go에서 저장하세요.");using(var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))using(var z=new ZipArchive(stream,ZipArchiveMode.Read)){if(!z.Entries.Any(e=>new[]{".sldasm",".sldprt",".slddrw"}.Contains(Path.GetExtension(e.FullName).ToLowerInvariant())))throw new Exception("ZIP 안에서 SolidWorks 모델 또는 도면을 찾지 못했습니다.");var a=Ask("저장된 ZIP 등록",new[]{"공식 개정","변경 메모"},new[]{(string)r["rev"],(string)r["memo"]});if(a==null)return;db.Run("update ver set ready=1,size="+stream.Length+",stamp="+Store.Q(Stamp)+",rev="+Store.Q(a["공식 개정"])+",memo="+Store.Q(a["변경 메모"])+" where id="+r["id"]);}RefreshView();}
    void Link(){var r=Version();if((string)r["ready"]!="1")throw new Exception("등록을 완료한 뒤 연결하세요.");string i=Pick("이 버전을 연결할 기록",Options("select id||' · '||kind||' · '||title from item where archived=0 and p="+r["p"]+" order by id desc"));if(i!=null){db.Run("insert or ignore into link values("+r["id"]+","+i+")");Details();}}
    void Details(){var r=Version();string[] refs=Options("select kind||' · '||title from item join link on i=id where v="+r["id"]);MessageBox.Show(r["name"]+" · V"+Convert.ToInt32(r["n"]).ToString("000")+" · "+r["rev"]+"\n"+r["memo"]+"\n\n"+Abs((string)r["path"])+"\n\n연결된 기록\n"+String.Join("\n",refs),"버전 상세");}
    void ItemDetail(){string i=Selected();ShowRecordDetails("연결된 파일\n"+String.Join("\n",Options("select d.name||' · '||printf('V%03d',n)||' · '||rev from link l join ver v on v.id=l.v join doc d on d.id=v.d where l.i="+i+" AND v.archived=0"))+"\n\n연결된 참고자료\n"+String.Join("\n",Options("select "+RefLabel+" from ref_link l join ref_ver v on l.v=v.id join ref_doc d on d.id=v.d where l.i="+i+" AND v.archived=0"))+"\n\n변경 이력\n"+String.Join("\n",Options("select stamp||' · '||change from history where i="+i+" order by rowid desc")));}
    void Extract(){var r=Version();if((string)r["ready"]!="1")throw new Exception("아직 예약 상태입니다.");string src=Abs((string)r["path"]);using(var dlg=new SaveFileDialog{FileName=Path.GetFileName(src),OverwritePrompt=false}){if(dlg.ShowDialog()!=DialogResult.OK)return;string dest=Path.GetFullPath(dlg.FileName);if(dest.StartsWith(Path.Combine(root,"attachments")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new Exception("보관 폴더 밖의 작업 위치를 선택하세요.");File.Copy(src,dest,false);MessageBox.Show("사본을 저장했습니다. ZIP은 별도 작업 폴더에 풀어 사용하세요.");}}
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread]static void Main(){SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);Guard(()=>{string dir=AppDomain.CurrentDomain.BaseDirectory;Directory.CreateDirectory(Path.Combine(dir,"data"));string version=Path.Combine(dir,"VERSION");
        if(File.Exists(version)&&File.ReadAllText(version).Trim()!=AppVersion)throw new InputNotice("실행 파일과 VERSION의 버전이 다릅니다. 같은 GitHub Release ZIP에서 Notebook.exe와 VERSION을 함께 복사해 주세요.");
        using(var locked=LockSession(dir))Application.Run(new Book(dir));});}
}
