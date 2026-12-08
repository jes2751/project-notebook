using System;
using System.Data;
using System.IO;
using System.IO.Compression;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

class Smoke {
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread] static int Main(){
        string folder=Path.Combine(Path.GetTempPath(),"project-notebook-smoke-"+Guid.NewGuid().ToString("N"));
        int failures=0;
        try{
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Directory.CreateDirectory(folder);
            CreateLegacyDatabase(folder);
            VerifyFailedDiaryBackup(folder);
            VerifyTrialUpgrade(folder);
            VerifyProjectMetadataUpgrade(folder);
            using(var book=new Book(folder)){
                book.Shown+=(s,e)=>book.BeginInvoke(new Action(()=>{
                    try{
                        book.VerifyLegacyAndRestore(folder);
                        book.SmokeTaskEditor();
                        book.VerifyParticipation();
                        book.VerifyZipRegistrationView();
                        book.VerifyProjectMetadata();
                        book.CaptureViews();
                        book.VerifyDiaryWorkflow(folder);
                        book.VerifyDiarySearch();
                        Console.WriteLine("Task add and edit passed.");
                    }
                    catch(Exception error){Console.Error.WriteLine(error);failures++;}
                    finally{book.CloseAfterSmoke();}
                }));
                Application.Run(book);
            }
        }catch(Exception error){Console.Error.WriteLine(error);failures++;}
        finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
        return failures;
    }
    static void VerifyFailedDiaryBackup(string folder){
        string copy=Path.Combine(folder,"migration-failure");
        Directory.CreateDirectory(Path.Combine(copy,"data"));
        string path=Path.Combine(copy,"data","workbook.db");
        File.Copy(Path.Combine(folder,"data","workbook.db"),path);
        var before=File.ReadAllBytes(path);
        File.WriteAllText(Path.Combine(copy,"backups"),"not a folder");
        bool failed=false;
        try{using(var book=new Book(copy)){}}
        catch(IOException){failed=true;}
        if(!failed||!before.SequenceEqual(File.ReadAllBytes(path)))throw new Exception("Backup failure did not leave the existing database untouched.");
        Console.WriteLine("Failed pre-upgrade backup leaves database unchanged.");
    }

    static void VerifyProjectMetadataUpgrade(string folder){
        string legacyFolder=Path.Combine(folder,"v110-project-upgrade");
        CreateLegacyDatabase(legacyFolder);
        string path=Path.Combine(legacyFolder,"data","workbook.db");
        using(var old=new Store(path,false)){
            old.Run("CREATE TABLE diary_group(id INTEGER PRIMARY KEY,day TEXT NOT NULL,project_id INTEGER NOT NULL REFERENCES project(id),title TEXT NOT NULL DEFAULT '');"
                +"INSERT INTO diary_group VALUES(1,'2026-12-01',1,'기존 회의');"
                +"UPDATE ver SET ready=0 WHERE id=1; PRAGMA user_version=11000");
        }
        var bytes=File.ReadAllBytes(path);
        string backups=Path.Combine(legacyFolder,"backups");
        File.WriteAllText(backups,"unavailable");
        bool failed=false;
        try{using(var book=new Book(legacyFolder)){book.DisposeSmokeStore();}}
        catch(IOException){failed=true;}
        if(!failed||!bytes.SequenceEqual(File.ReadAllBytes(path)))throw new Exception("Project upgrade changed the DB before its backup.");
        File.Delete(backups);
        using(var book=new Book(legacyFolder)){book.VerifyExistingProjectMetadata();}
        using(var backup=new Store(Directory.GetFiles(backups,"before-*.db").Single(),false)){
            if(backup.Run("PRAGMA user_version").Rows[0][0].ToString()!="11000"
                ||backup.Run("PRAGMA table_info(project)").Rows.Cast<DataRow>().Any(row=>row["name"].ToString()=="project_year"))
                throw new Exception("Project upgrade backup was made after the schema changed.");
        }
        Console.WriteLine("v1.10.0 project migration and failed backup preserve existing IDs, file links, attachments and meetings.");
    }

    static void VerifyTrialUpgrade(string folder){
        string trial=Path.Combine(folder,"v190-upgrade");
        CreateLegacyDatabase(trial);
        string path=Path.Combine(trial,"data","workbook.db");
        // Populate the exact diary columns used by v1.9.0 before adding the title.
        using(var legacy=new Store(path,false)){
            legacy.Run("CREATE TABLE diary_group(id INTEGER PRIMARY KEY,day TEXT NOT NULL,project_id INTEGER NOT NULL REFERENCES project(id));"
                +"CREATE TABLE diary_bullet(id INTEGER PRIMARY KEY,group_id INTEGER NOT NULL REFERENCES diary_group(id),position INTEGER NOT NULL,depth INTEGER NOT NULL DEFAULT 0,body TEXT NOT NULL,deleted INTEGER NOT NULL DEFAULT 0,work_id INTEGER UNIQUE REFERENCES item(id));"
                +"INSERT INTO diary_group VALUES(1,'2026-12-01',1); INSERT INTO diary_bullet VALUES(1,1,0,0,'시험판에 저장한 메모',0,1);"
                +"INSERT INTO ver(id,d,n,path,ready) VALUES(3,1,3,'attachments/P1/D1/V003/reserved.zip',0); INSERT INTO link VALUES(3,2)");
        }
        string loose=Path.Combine(trial,"attachments","P1","D1","V003","reserved.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(loose));
        File.WriteAllText(loose,"existing file on disk");
        string backups=Path.Combine(trial,"backups");
        var before=File.ReadAllBytes(path);
        File.WriteAllText(backups,"locked backup location");
        bool failed=false;
        try{using(var book=new Book(trial)){}}
        catch(IOException){failed=true;}
        if(!failed||!before.SequenceEqual(File.ReadAllBytes(path)))throw new Exception("The v1.9.0 title migration modified a DB after a failed backup.");
        File.Delete(backups);

        foreach(bool proceed in new[]{false,true}){
            bool canceled=false, shown=false;
            Exception failure=null;
            using(var timer=new Timer{Interval=100}){
                timer.Tick+=(sender,args)=>{
                    var dialog=Application.OpenForms.Cast<Form>().SingleOrDefault(form=>form.Text=="미완료 파일 예약");
                    if(dialog==null)return;
                    timer.Stop();
                    try{
                        if(!Directory.GetFiles(backups,"before-*.db").Any()||!dialog.Controls.OfType<TextBox>().Any(box=>box.Text.Contains("V003")&&box.Text.Contains("reserved.zip")))
                            throw new Exception("The reservation was not listed after the backup.");
                        shown=true;
                        dialog.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().Single(b=>b.Text==(proceed?"삭제하고 계속":"취소")).PerformClick();
                    }catch(Exception error){failure=error;dialog.Close();}
                };
                timer.Start();
                try{using(var book=new Book(trial)){book.VerifyRetiredReservationsAndZip(loose);}}
                catch(OperationCanceledException){canceled=true;}
            }
            if(failure!=null)throw failure;
            if(!shown||canceled==proceed)throw new Exception("The migration did not honor the reservation choice.");
            if(!proceed&&!before.SequenceEqual(File.ReadAllBytes(path)))throw new Exception("Cancel modified the trial DB.");
        }
        int backupsAfter=Directory.GetFiles(backups,"before-*.db").Length;
        using(var reopened=new Book(trial)){reopened.DisposeSmokeStore();}
        if(Directory.GetFiles(backups,"before-*.db").Length!=backupsAfter)throw new Exception("The completed upgrade ran twice.");
        foreach(string snapshot in Directory.GetFiles(backups,"before-*.db")){
            using(var old=new Store(snapshot,false)){
                if(old.Run("SELECT 1 FROM ver WHERE id=3 AND ready=0").Rows.Count!=1||
                   old.Run("PRAGMA table_info(diary_group)").Rows.Cast<DataRow>().Any(row=>row["name"].ToString()=="title"))
                    throw new Exception("The snapshot was written after reservation deletion or title migration.");
            }
        }
        Console.WriteLine("Trial DB upgrade, backup failure, reservation cancel/confirm, ZIP byte copy, and rerun passed.");
    }

    static void CreateLegacyDatabase(string folder){
        Directory.CreateDirectory(Path.Combine(folder,"data"));
        Directory.CreateDirectory(Path.Combine(folder,"attachments"));
        File.WriteAllText(Path.Combine(folder,"attachments","legacy.txt"),"v1.4.0 attachment");
        using(var legacy=new Store(Path.Combine(folder,"data","workbook.db"))){
            legacy.Run("DROP TABLE history;DROP TABLE link;DROP TABLE ver;DROP TABLE doc;DROP TABLE item;DROP TABLE project");
            legacy.Run("PRAGMA foreign_keys=ON; PRAGMA busy_timeout=4000; CREATE TABLE IF NOT EXISTS project(id INTEGER PRIMARY KEY,name TEXT NOT NULL UNIQUE); CREATE TABLE IF NOT EXISTS item(id INTEGER PRIMARY KEY,p INTEGER NOT NULL REFERENCES project(id),kind TEXT NOT NULL,title TEXT NOT NULL,stage TEXT,start TEXT,due TEXT,status TEXT,note TEXT,scope TEXT,owner TEXT,priority TEXT); CREATE TABLE IF NOT EXISTS doc(id INTEGER PRIMARY KEY,p INTEGER NOT NULL REFERENCES project(id),name TEXT NOT NULL,UNIQUE(p,name)); CREATE TABLE IF NOT EXISTS ver(id INTEGER PRIMARY KEY,d INTEGER NOT NULL REFERENCES doc(id),n INTEGER NOT NULL,path TEXT NOT NULL UNIQUE,rev TEXT,memo TEXT,stamp TEXT,ready INTEGER DEFAULT 0,size INTEGER DEFAULT 0,UNIQUE(d,n)); CREATE TABLE IF NOT EXISTS link(v INTEGER REFERENCES ver(id),i INTEGER REFERENCES item(id),PRIMARY KEY(v,i)); CREATE TABLE IF NOT EXISTS history(i INTEGER REFERENCES item(id),stamp TEXT,change TEXT);");
            legacy.Run("ALTER TABLE doc ADD COLUMN category TEXT NOT NULL DEFAULT '미분류'");
            legacy.Run("create table if not exists ref_doc(id integer primary key,title text not null,category text,number text,publisher text,tags text); create table if not exists ref_ver(id integer primary key,d integer not null references ref_doc(id),n integer not null,rev text,issued text,stamp text,path text not null unique,unique(d,n)); create table if not exists ref_link(v integer not null references ref_ver(id),i integer not null references item(id),primary key(v,i));");
            legacy.Run("INSERT INTO project(id,name) VALUES(1,'설계 검토');INSERT INTO item(id,p,kind,title,stage,start,due,status,note,scope,owner,priority) VALUES(1,1,'업무','열해석 검토','CDR','2026-11-01','2026-11-02','진행 중','검토 의견','하우징','설계','높음'),(2,1,'업무일지','기록 예시','기타','2026-11-01','2026-11-01','기록','','','','보통'),(3,1,'이슈','간섭 확인','기타','2026-11-01','2026-11-01','미해결','','','','보통');INSERT INTO doc(id,p,name,category) VALUES(1,1,'열해석 모델','CAD 모델·패키지');INSERT INTO ver(id,d,n,path,ready) VALUES(1,1,1,'attachments/legacy.txt',1),(2,1,2,'attachments/missing.txt',1);INSERT INTO link(v,i) VALUES(1,1),(1,2),(1,3);INSERT INTO history(i,stamp,change) VALUES(1,'2026-11-01','수정 내역'),(2,'2026-11-01','일지 이력'),(3,'2026-11-01','이슈 이력')");
        }
    }
}

partial class Book {
    internal void VerifyExistingProjectMetadata(){
        var row=db.Run("SELECT name,project_year,project_code FROM project WHERE id=1").Rows[0];
        if(row[0].ToString()!="설계 검토"||row[1].ToString()!=""||row[2].ToString()!=""
            ||db.Run("SELECT 1 FROM link l JOIN ver v ON v.id=l.v WHERE l.i=1 AND v.id=1").Rows.Count!=1
            ||db.Run("SELECT title FROM diary_group WHERE id=1").Rows[0][0].ToString()!="기존 회의"
            ||File.ReadAllText(Abs("attachments/legacy.txt"))!="v1.4.0 attachment")
            throw new Exception("Existing project metadata or references were lost.");
        db.Dispose();
    }

    static void ExpectProjectNotice(Action action,string expected){
        try{action();}
        catch(InputNotice notice){if(notice.Message.Contains(expected))return;throw;}
        throw new Exception("Project validation did not reject: "+expected);
    }

    internal void VerifyProjectMetadata(){
        var current=DateTime.Today.Year.ToString();
        var previous=(DateTime.Today.Year-1).ToString();
        string first=SaveProject(null," 위성 제어기 ","   OBC-01  ",current);
        if(db.Run("SELECT project_code FROM project WHERE id="+Store.Q(first)).Rows[0][0].ToString()!="OBC-01")
            throw new Exception("Adding a project stored whitespace around its code.");
        ExpectProjectNotice(()=>SaveProject(null,"코드 공백 검증","  OBC-01   ",current),DuplicateProjectCode);
        ExpectProjectNotice(()=>SaveProject(null,"  위성 제어기  ","",previous),DuplicateProjectName);
        SaveProject(null,"Structure","",current);
        ExpectProjectNotice(()=>SaveProject(null," structure ","other",previous),DuplicateProjectName);
        ExpectProjectNotice(()=>SaveProject(null,"열진공 검토"," obc-01 ",current),DuplicateProjectCode);
        string prior=SaveProject(null,"열진공 검토","obc-01",previous);
        SaveProject(null,"기구 도면","",current);
        SaveProject(null,"병행 검토"," ","");
        string undated=SaveProject(null,"미정 시험"," TRR-01 ","");
        ExpectProjectNotice(()=>SaveProject(null,"미정 시험 추가"," trr-01 ",""),DuplicateProjectCode);
        foreach(string invalid in new[]{"2009","210","20A6","１２３４",(DateTime.Today.Year+6).ToString()})
            ExpectProjectNotice(()=>SaveProject(null,"범위 오류","",invalid),"4자리 숫자");
        string boundary=SaveProject(null,"연도 하한","", "2010");
        string future=SaveProject(null,"연도 상한","",(DateTime.Today.Year+5).ToString());
        ExpectProjectNotice(()=>SaveProject(first,"미정 시험","OBC-01",current),DuplicateProjectName);
        ExpectProjectNotice(()=>SaveProject(first,"위성 제어기"," obc-01 ",previous),DuplicateProjectCode);

        LoadProjects();projects.SelectedValue=first;
        string output=Environment.GetEnvironmentVariable("NOTEBOOK_SCREENSHOTS");
        if(!String.IsNullOrEmpty(output))Directory.CreateDirectory(output);
        Exception failure=null;
        bool opened=false;
        using(var timer=new Timer{Interval=100}){
            timer.Tick+=(sender,args)=>{
                var form=Application.OpenForms.Cast<Form>().FirstOrDefault(window=>window.Text=="프로젝트 수정");
                if(form==null)return;
                timer.Stop();opened=true;
                try{
                    var inputs=Descendants(form).OfType<TextBox>().ToArray();
                    if(inputs.Length!=3||inputs[1].Text!="OBC-01"||inputs[2].Text!=current)
                        throw new Exception("Project edit did not show saved name, code and editable year.");
                    inputs[0].Text="위성 제어기 개량";
                    inputs[1].Text=" OBC-02 ";
                    if(form.Width>440||form.Height>310||form.WindowState!=FormWindowState.Normal)
                        throw new Exception("The project editor opened larger than needed.");
                    if(!String.IsNullOrEmpty(output)){
                        SizePreview(this);
                        using(var context=new Bitmap(1280,800))
                        using(var popup=new Bitmap(form.Width,form.Height))
                        using(var canvas=Graphics.FromImage(context)){
                            DrawToBitmap(context,new Rectangle(Point.Empty,context.Size));
                            form.DrawToBitmap(popup,new Rectangle(Point.Empty,popup.Size));
                            canvas.DrawImageUnscaled(popup,(context.Width-popup.Width)/2,(context.Height-popup.Height)/2);
                            context.Save(Path.Combine(output,"project-edit-compact.png"),ImageFormat.Png);
                        }
                    }
                    Descendants(form).OfType<Button>().Single(button=>button.Text=="확인").PerformClick();
                }catch(Exception error){failure=error;form.Close();}
            };
            timer.Start();ManageProject(false);
        }
        if(failure!=null)throw failure;
        string expected=current+" · OBC-02 · 위성 제어기 개량";
        if(db.Run("SELECT project_code FROM project WHERE id="+Store.Q(first)).Rows[0][0].ToString()!="OBC-02")
            throw new Exception("Editing a project stored whitespace around its code.");
        ExpectProjectNotice(()=>SaveProject(null,"수정 후 코드 검증","  obc-02  ",current),DuplicateProjectCode);
        if(!opened||Project!=first||projects.Text!=expected)
            throw new Exception("Project edit did not update the label or retain the ID.");
        if(!ProjectYearChoices().Rows.Cast<DataRow>().Select(row=>row["name"].ToString()).SequenceEqual(
            new[]{"전체 연도",(DateTime.Today.Year+5).ToString(),current,previous,"2010","연도 없음"}))
            throw new Exception("Project year options are not distinct and newest first.");
        projectYears.SelectedValue=previous;
        if(Project!="0"||projects.Items.Count!=2||!ProjectChoices(year:previous).Rows.Cast<DataRow>().Any(row=>row["id"].ToString()==prior))
            throw new Exception("Selecting a different year did not restrict projects.");
        projectYears.SelectedValue=NoProjectYear;
        if(!ProjectChoices(year:NoProjectYear).Rows.Cast<DataRow>().Any(row=>row["id"].ToString()==undated&&row["name"].ToString()=="TRR-01 · 미정 시험")
            ||ProjectChoices(year:NoProjectYear).Rows.Cast<DataRow>().Any(row=>row["id"].ToString()==boundary||row["id"].ToString()==future))
            throw new Exception("Undated projects are grouped incorrectly.");
        projectYears.SelectedValue=current;
        projects.SelectedValue=first;
        int yearIndex=todayHeader.Controls.GetChildIndex(projectYears);
        int projectIndex=todayHeader.Controls.GetChildIndex(projects);
        if(todayHeader.Controls[yearIndex-1].Text!="연도"||todayHeader.Controls[projectIndex-1].Text!="프로젝트")
            throw new Exception("Project filters lack their preceding labels.");
        if(!String.IsNullOrEmpty(output))CaptureDiary(this,output,"project-year-labels.png");
        Console.WriteLine("Compact project dialog, filter labels and trimmed code duplication passed.");

        var date=new DateTime(2026,10,14);
        string group=NewDiaryGroup(date,first,"센서 정렬 회의");
        string bullet=DiaryBullets(group).Rows[0]["id"].ToString();
        db.Run("UPDATE diary_bullet SET body='모델 좌표계 확인' WHERE id="+Store.Q(bullet));
        foreach(string query in new[]{"obc-02",current}){
            var result=SearchDiaryBullets(query,"0");
            if(result.Rows.Count!=1||result.Rows[0]["프로젝트"].ToString()!=expected
                ||DiaryGroupChoices(date,query).Single().IndexOf(expected,StringComparison.Ordinal)<0)
                throw new Exception("Diary candidate lookup failed for "+query);
        }
        projectYears.SelectedIndex=0;projects.SelectedValue="0";
        Console.WriteLine("Project name/code duplicates, optional fields, year limits, edit labels, year filtering and diary metadata lookup passed.");
    }

    internal void DisposeSmokeStore(){db.Dispose();}

    internal void VerifyRetiredReservationsAndZip(string loose){
        if(!HasColumn("ver","ready")||!HasColumn("diary_group","title")
            ||db.Run("SELECT 1 FROM ver WHERE id=3 UNION ALL SELECT 1 FROM link WHERE v=3").Rows.Count!=0
            ||db.Run("SELECT 1 FROM diary_bullet WHERE work_id=1 AND body='시험판에 저장한 메모'").Rows.Count!=1
            ||db.Run("SELECT title FROM diary_group WHERE id=1").Rows[0][0].ToString()!=""
            ||db.Run("SELECT 1 FROM ver WHERE id=1 AND ready=1").Rows.Count!=1
            ||File.ReadAllText(loose)!="existing file on disk")
            throw new Exception("Reservation cleanup or preservation was incorrect.");
        string source=Path.Combine(root,"모델.zip");
        using(var zip=new ZipArchive(File.Create(source),ZipArchiveMode.Create))
        using(var content=new StreamWriter(zip.CreateEntry("assembly.txt").Open()))content.Write("Example model bundle");
        SaveProjectFile("1","열해석 모델","CAD 모델·패키지","A","예시",source,"1");
        string stored=db.Run("SELECT path FROM ver WHERE rev='A'").Rows[0][0].ToString();
        if(Path.GetFileName(stored)!=Path.GetFileName(source)||Path.GetFileName(Path.GetDirectoryName(stored))!="V004"
            ||!File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(Abs(stored))))
            throw new Exception("The user ZIP was not preserved byte for byte in the version folder.");
        db.Dispose();
    }

    internal void CloseAfterSmoke(){ready=false;Close();}

    internal void SmokeTaskEditor(){
        db.Run("INSERT INTO project(name) VALUES('Smoke')");
        LoadProjects();
        string projectId=db.Run("SELECT id FROM project WHERE name='Smoke'").Rows[0][0].ToString();
        projects.SelectedValue=projectId;
        scheduleView="업무";tabs.SelectTab(tabs.TabPages.Cast<TabPage>().Single(t=>t.Text=="일정"));

        DriveTaskEditor(false,"선행 작업",false);
        string prerequisite=db.Run("SELECT id FROM item WHERE title='선행 작업'").Rows[0][0].ToString();
        DriveTaskEditor(false,"후속 업무",true);
        var task=db.Run("SELECT id,predecessor FROM item WHERE title='후속 업무'").Rows[0];
        if(task["predecessor"].ToString()!=prerequisite)throw new Exception("Add: predecessor was not saved.");
        var gridRow=grid.Rows.Cast<DataGridViewRow>().Single(r=>r.Cells["ID"].Value.ToString()==task["id"].ToString());
        grid.CurrentCell=gridRow.Cells["제목"];
        DriveTaskEditor(true,"수정한 업무",false);
        var saved=db.Run("SELECT title,predecessor FROM item WHERE id="+Store.Q(task["id"].ToString())).Rows[0];
        if(saved["title"].ToString()!="수정한 업무"||saved["predecessor"].ToString()!=prerequisite)throw new Exception("Edit: title was not updated or predecessor changed.");
    }

    internal void VerifyLegacyAndRestore(string folder){
        if(db.Run("SELECT 1 FROM item WHERE title='열해석 검토' AND archived=0 AND participation='담당'").Rows.Count!=1)throw new Exception("Legacy row missing");
        if(File.ReadAllText(Abs("attachments/legacy.txt"))!="v1.4.0 attachment")throw new Exception("Legacy attachment changed");
        string near=Store.Q(DateTime.Today.AddDays(7).ToString("yyyy-MM-dd")),far=Store.Q(DateTime.Today.AddDays(8).ToString("yyyy-MM-dd"));
        db.Run("UPDATE item SET review_needed=1,due="+Store.Q(DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"))+" WHERE id=1");
        db.Run("INSERT INTO item(p,kind,title,due,status) VALUES(1,'업무','7일 이내 업무',"+near+",'예정'),(1,'업무','8일 이후 업무',"+far+",'예정')");
        db.Run("INSERT INTO deliverable(id,p,title,stage,scope,target,status) VALUES(1,1,'조립 검토서','CDR','하우징',"+near+",'검토 중'),(2,1,'8일 이후 산출물','TRR','하우징',"+far+",'예정')");
        db.Run("UPDATE item SET start="+Store.Q(Today)+" WHERE id=2");
        db.Run("INSERT INTO item(p,kind,title,start,due,status,review_needed,archived) VALUES"+
            "(1,'업무','나중에 확인할 업무',"+far+","+far+",'진행 중',1,0),"+
            "(1,'업무','기한 없는 확인 업무',"+Store.Q(Today)+",NULL,'예정',1,0),"+
            "(1,'업무','완료한 확인 업무',"+near+","+near+",'완료',1,0),"+
            "(1,'업무','삭제한 확인 업무',"+near+","+near+",'예정',1,1),"+
            "(1,'이슈','해결한 이슈',"+Store.Q(Today)+","+near+",'해결',0,0),"+
            "(1,'업무일지','이전 업무일지',"+Store.Q(DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"))+","+near+",'기록',0,0)");
        db.Run("INSERT INTO deliverable(p,title,stage,scope,target,status) VALUES"+
            "(1,'지연 산출물','PDR','',"+Store.Q(DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"))+",'작성 중'),"+
            "(1,'제출한 산출물','CDR','',"+near+",'제출 완료')");
        for(int id=1;id<=3;id++){
            SetArchived("item",id.ToString(),true);
            if(db.Run("SELECT 1 FROM item WHERE archived=1 AND id="+id).Rows.Count!=1)throw new Exception("Archive did not hide item");
        }
        var restoreChoices=RestoreOptions(false);
        foreach(string kind in new[]{"업무","이슈","업무일지"}){
            if(!restoreChoices.Any(choice=>choice.Contains(" / "+kind+" / ")))throw new Exception("Missing restore choice: "+kind);
            Console.WriteLine("Restoring "+kind);
            RestoreTodayRecord(kind);
        }
        Console.WriteLine("Today restore menu restored work, issue and diary.");
        SetArchived("deliverable","1",true);
        SetArchived("deliverable","1",false);
        if(db.Run("SELECT 1 FROM item i JOIN link l ON l.i=i.id JOIN history h ON h.i=i.id WHERE i.archived=0").Rows.Count!=3)throw new Exception("Restore lost links or history");
        RefreshView();
        var expected=new[]{"업무|열해석 검토|지연","업무|7일 이내 업무|마감 예정","업무|나중에 확인할 업무|","업무|기한 없는 확인 업무|","이슈|간섭 확인|"};
        var actual=grid.Rows.Cast<DataGridViewRow>().Select(row=>row.Cells["유형"].Value+"|"+row.Cells["제목"].Value+"|"+row.Cells["마감"].Value);
        if(!expected.OrderBy(x=>x).SequenceEqual(actual.OrderBy(x=>x)))throw new Exception("Today rows or types are incorrect: "+String.Join(", ",actual));
        foreach(string title in new[]{"나중에 확인할 업무","기한 없는 확인 업무"}){
            var row=grid.Rows.Cast<DataGridViewRow>().Single(candidate=>candidate.Cells["제목"].Value.ToString()==title);
            if(row.Cells["확인"].Value.ToString()!="확인 필요")throw new Exception("Review flag missing.");
        }
        var outputs=summaryDeliverables.Rows.Cast<DataGridViewRow>().Select(row=>row.Cells["유형"].Value+"|"+row.Cells["산출물"].Value+"|"+row.Cells["마감"].Value);
        if(!outputs.SequenceEqual(new[]{"산출물|지연 산출물|지연","산출물|조립 검토서|마감 예정"}))throw new Exception("Today deliverables are incorrect.");
        if(todayDiary.Rows.Count!=1||todayDiary.Rows[0].Cells["제목"].Value.ToString()!="기록 예시")throw new Exception("Today diary is not in its own card.");
        if(!totals.Select(label=>label.Text).SequenceEqual(new[]{"2","0","3","1"}))throw new Exception("Dashboard counts differ from the visible fixtures.");
        if(!grid.AllowDrop||!todayDiary.AllowDrop||!referenceGrid.AllowDrop||grid.ContextMenuStrip==null||todayDiary.ContextMenuStrip==null)throw new Exception("Today record commands are not wired.");
        Console.WriteLine("Today includes due work, review work without a near due date, open issues, today's logs and due deliverables.");
        Console.WriteLine("v1.4.0 migration, archive and restore, due-date boundaries passed.");
        Directory.CreateDirectory(Path.Combine(folder,"backups"));
        string backup=Path.Combine(folder,"backups","project-notebook-"+Today+".zip");
        Func<int,string> backupDate=days=>Path.Combine(folder,"backups","project-notebook-"+DateTime.Today.AddDays(-days).ToString("yyyy-MM-dd")+".zip");
        File.WriteAllText(backupDate(60),"old snapshot");
        db.Run("DELETE FROM ver WHERE id=2");
        DailyBackup();
        if(!File.Exists(backupDate(60)))throw new Exception("A prior backup was removed after a long break.");
        foreach(int days in new[]{10,20,30,40,50,70})File.WriteAllText(backupDate(days),"snapshot");
        string olderSameDay=Path.Combine(folder,"backups","project-notebook-"+DateTime.Today.AddDays(-60).ToString("yyyy-MM-dd")+"-090000000-00abc001.zip");
        File.WriteAllText(olderSameDay,"earlier snapshot");
        File.SetLastWriteTimeUtc(olderSameDay,DateTime.UtcNow.AddDays(-1));
        db.Run("UPDATE item SET note='same day update' WHERE id=1");
        db.Run("INSERT INTO ver(id,d,n,path) VALUES(2,1,2,'attachments/missing.txt')");
        string[] missing;
        string cleanup;
        WriteBackup(out missing,out cleanup);
        if(cleanup!="")throw new Exception(cleanup);
        if(missing.Length!=1||File.Exists(backupDate(70))||File.Exists(olderSameDay)||Directory.GetFiles(Path.Combine(folder,"backups"),"*.zip").Length!=7)throw new Exception("Backup retention or missing-file notice failed");
        foreach(int days in new[]{10,20,30,40,50,60})if(!File.Exists(backupDate(days)))throw new Exception("One of the latest seven backup dates was removed.");
        Console.WriteLine("Latest seven distinct backup dates retained, including dates older than one week.");
        string recovered=Path.Combine(folder,"recovered");
        using(var file=File.OpenRead(backup))
        using(var zip=new ZipArchive(file,ZipArchiveMode.Read)){
            if(zip.GetEntry("누락 파일.txt")==null)throw new Exception("Missing-file report not stored");
            foreach(string name in new[]{"data/workbook.db","attachments/legacy.txt"}){
                string destination=Path.Combine(recovered,name);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                using(var source=zip.GetEntry(name).Open())
                using(var output=File.Create(destination))source.CopyTo(output);
            }
        }
        using(var reopened=new Book(recovered)){
            if(reopened.db.Run("SELECT note FROM item WHERE id=1").Rows[0][0].ToString()!="same day update")throw new Exception("Latest update missing in recovered backup");
            if(File.ReadAllText(reopened.Abs("attachments/legacy.txt"))!="v1.4.0 attachment")throw new Exception("Recovered attachment changed");
            reopened.db.Dispose();
        }
        db.Run("DELETE FROM ver WHERE id=2");
        Console.WriteLine("Same-day backup replacement, retention, missing-file handling and restore passed.");
    }

    internal void CaptureViews(){
        string output=Environment.GetEnvironmentVariable("NOTEBOOK_SCREENSHOTS");
        if(String.IsNullOrEmpty(output))return;
        Directory.CreateDirectory(output);
        projects.SelectedValue="0";
        tabs.SelectTab(0);
        SeedDenseToday();
        if(!SetWindowPos(Handle,IntPtr.Zero,0,0,1280,800,0x0416))throw new Exception("Preview size could not be set.");
        foreach(TabPage page in tabs.TabPages){
            tabs.SelectTab(page);
            Application.DoEvents();
            if(page.Text=="오늘"){todayViewport.AutoScrollPosition=Point.Empty;ArrangeTodayCards();}
            string expectedPrimary=page.Text=="오늘"?"+ 업무 추가":page.Text=="일정"?"업무 추가":page.Text=="기록"?"업무일지 추가":page.Text=="산출물"?"산출물 추가":"파일 추가";
            if(page.Text!="오늘"&&(!grid.ColumnHeadersVisible||grid.CellBorderStyle!=DataGridViewCellBorderStyle.SingleHorizontal))
                throw new Exception("Shared table style missing on "+page.Text);
            if(page.Text!="오늘"&&grid.Columns.Cast<DataGridViewColumn>().Any(column=>column.Name!="ID"&&!column.Visible))throw new Exception("A table column stayed hidden after navigating from Today: "+page.Text);
            if(commands.Controls[0].Text!=expectedPrimary||commands.Controls[commands.Controls.Count-1].Text!="더보기 ▾")throw new Exception("Toolbar order is incorrect on "+page.Text);
            using(var screenshot=new Bitmap(Width,Height)){
                DrawToBitmap(screenshot,new Rectangle(Point.Empty,screenshot.Size));
                screenshot.Save(Path.Combine(output,page.Text+".png"),ImageFormat.Png);
            }
        }
        CaptureAdditionalViews(output);
        tabs.SelectTab(0);
        for(int i=0;i<3;i++){
            int percent=new[]{100,125,150}[i];
            float factor=new[]{1f,1.25f,1.5f}[i];
            if(i>0){
                float previous=i==1?1f:1.25f;
                float zoom=factor/previous;
                Scale(new SizeF(zoom,zoom));
                Font=new Font(Font.FontFamily,Font.Size*zoom,Font.Style);
                var headings=new[]{taskCard,deliverableCard,referenceCard,diaryCard}
                    .SelectMany(card=>card.Controls.OfType<Label>().Where(label=>label.Font.Bold));
                foreach(var label in totals.Concat(headings).Concat(new[]{screenTitle}))
                    label.Font=new Font(label.Font.FontFamily,label.Font.Size*zoom,label.Font.Style);
            }
            previewScale=factor;
            int previewWidth=(int)(1280*factor),previewHeight=(int)(800*factor);
            if(!SetWindowPos(Handle,IntPtr.Zero,0,0,previewWidth,previewHeight,0x0416)||Width!=previewWidth||Height!=previewHeight)throw new Exception("Windows preview size was constrained: "+Width+"x"+Height);
            RefreshView();
            Application.DoEvents();
            todayViewport.AutoScrollPosition=Point.Empty;ArrangeTodayCards();
            if(i==0 && todayViewport.VerticalScroll.Visible)
                throw new Exception("The 1280x800 dashboard needs outer scrolling at 100 percent.");
            if(summaryDeliverables.DisplayedRowCount(false)<3||referenceGrid.DisplayedRowCount(false)<3)
                throw new Exception("A side list has fewer than three visible rows at "+percent);
            if(referenceGrid.ScrollBars!=ScrollBars.Vertical||summaryDeliverables.ScrollBars!=ScrollBars.Vertical)
                throw new Exception("Side lists allow horizontal scrolling.");
            for(int metric=0;metric<tiles.Length;metric++){
                var tile=tiles[metric];var number=totals[metric];
                if(number.Bottom>tile.ClientSize.Height-tile.Padding.Bottom||number.Height<number.PreferredHeight)
                    throw new Exception("Metric number clips at "+percent);
                if(metric<metricDetails.Length&&metricDetails[metric].Bottom>tile.ClientSize.Height-tile.Padding.Bottom)
                    throw new Exception("Metric breakdown clips at "+percent);
            }
            if(!taskCard.Controls.OfType<Label>().Any(label=>label.Font.Size>grid.Font.Size))
                throw new Exception("Section heading is not larger than body at "+percent);
            if(grid.ColumnHeadersVisible||grid.SelectedRows.Count>0||grid.SelectedCells.Count>0)
                throw new Exception("The task list must open without headers or a highlighted row.");
            using(var screenshot=new Bitmap(Width,Height)){
                DrawToBitmap(screenshot,new Rectangle(Point.Empty,screenshot.Size));
                screenshot.Save(Path.Combine(output,"today-"+percent+".png"),ImageFormat.Png);
            }
        }
        Console.WriteLine("Today layout, counters, scrolling and screenshots passed.");
    }

    void CaptureAdditionalViews(string output){
        scheduleView="간트";tabs.SelectTab(1);CaptureSection(output,"일정-간트");
        recordView="이슈";tabs.SelectTab(2);CaptureSection(output,"기록-이슈");
        fileView="설계 자료실";tabs.SelectTab(4);CaptureSection(output,"자료-설계자료실");
        scheduleView="업무";recordView="업무일지";fileView="파일·버전";
    }

    void CaptureSection(string output,string name){
        RefreshView();Application.DoEvents();
        using(var picture=new Bitmap(Width,Height)){
            DrawToBitmap(picture,new Rectangle(Point.Empty,picture.Size));
            picture.Save(Path.Combine(output,name+".png"),ImageFormat.Png);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);

    void SeedDenseToday(){
        string yesterday=Store.Q(DateTime.Today.AddDays(-4).ToString("yyyy-MM-dd"));
        string today=Store.Q(Today);
        for(int i=1;i<=5;i++){
            string title=Store.Q("탑재체 열진공 시험 전 조립 인터페이스 검토 "+i);
            db.Run("INSERT INTO deliverable(p,title,stage,scope,target,status) VALUES(1,"+title+",'CDR','하우징',"+today+",'검토 중')");
            db.Run("INSERT INTO item(p,kind,title,start,due,status,participation) VALUES(1,'업무',"+title+","+yesterday+",'','예정','참고')");
        }
        db.Run("INSERT INTO item(p,kind,title,start,due,status) VALUES(1,'업무','열해석 모델 경계조건 및 결과표 검토',"+yesterday+","+yesterday+",'진행 중')");
        db.Run("UPDATE item SET review_needed=1 WHERE title IN ('열해석 검토','수정한 업무','7일 이내 업무')");
        RefreshView();
        foreach(string title in new[]{"열해석 검토","수정한 업무","7일 이내 업무"}){
            var row=grid.Rows.Cast<DataGridViewRow>().Single(item=>item.Cells["제목"].Value.ToString()==title);
            string[] lines=row.Cells["상태"].FormattedValue.ToString().Split(new[]{"\r\n"},StringSplitOptions.None);
            string expected=title=="열해석 검토"?"지연 1일":title=="수정한 업무"?"오늘 마감":DateTime.Today.AddDays(7).ToString("yyyy-MM-dd");
            if(!lines.SequenceEqual(new[]{expected,"확인 필요"}))throw new Exception("Deadline and review did not appear together: "+title);
        }
        if(metricDetails[0].Text!="업무 3 · 산출물 1"||metricDetails[1].Text!="업무 2 · 산출물 5")
            throw new Exception("Dashboard breakdown differs from the fixture counts.");
        Console.WriteLine("Overdue, today and future deadlines retain the review label; metric components verified.");
        var order=grid.Rows.Cast<DataGridViewRow>().Select(row=>{
            string kind=Convert.ToString(row.Cells["유형"].Value),due=Convert.ToString(row.Cells["마감"].Value);
            return kind=="이슈"?4:due=="지연"?0:due=="오늘 마감"?1:due=="마감 예정"?2:3;
        }).ToArray();
        if(!order.SequenceEqual(order.OrderBy(i=>i)))throw new Exception("Today task sort order is incorrect.");
        var upcoming=grid.Rows.Cast<DataGridViewRow>().Where(row=>Convert.ToString(row.Cells["마감"].Value)=="마감 예정").Select(row=>Convert.ToString(row.Cells["마감일"].Value)).ToArray();
        if(!upcoming.SequenceEqual(upcoming.OrderBy(date=>date)))throw new Exception("Upcoming tasks are not in date order.");
    }

    internal void VerifyDiaryWorkflow(string folder){
        var date=new DateTime(2026,12,1);
        string group=NewDiaryGroup(date,"1"),parent=DiaryBullets(group).Rows[0]["id"].ToString();
        if(!Directory.GetFiles(Path.Combine(folder,"backups"),"before-*.db").Any())
            throw new Exception("Missing pre-migration backup.");
        string backup=Directory.GetFiles(Path.Combine(folder,"backups"),"before-*.db").Single();
        using(var prior=new Store(backup,false)){
            if(prior.Run("SELECT 1 FROM sqlite_master WHERE name='diary_bullet'").Rows.Count!=0||
               prior.Run("SELECT 1 FROM item WHERE id=1").Rows.Count!=1)throw new Exception("Pre-migration snapshot is incorrect.");
        }
        Exception failure=null;
        using(var timer=new Timer{Interval=120}){
            timer.Tick+=(sender,args)=>{
                var form=Application.OpenForms.Cast<Form>().FirstOrDefault(window=>window.Text=="업무일지");
                if(form==null)return;
                timer.Stop();
                try{
                    Descendants(form).OfType<TextBox>().Single(box=>box.AccessibleName=="회의/메모 제목").Text="진동시험 준비 회의";
                    var input=Descendants(form).OfType<DiaryText>().Single();
                    input.Text="진동시험 절차서 검토 12/3까지";
                    input.AddBullet();
                    input=Descendants(form).OfType<DiaryText>().Last();
                    input.PasteLines("치구 도면과 체결 위치 비교\r\n시험소에 센서 배치 확인");
                    var boxes=Descendants(form).OfType<DiaryText>().ToArray();
                    boxes[1].Indent(1);
                    Descendants(form).OfType<DiaryText>().Last().Indent(1);
                }catch(Exception error){failure=error;}
                finally{form.Close();}
            };
            timer.Start();
            OpenDiary(date,group,parent);
        }
        if(failure!=null)throw failure;
        using(var reopened=new Store(Path.Combine(folder,"data","workbook.db"),false)){
            if(reopened.Run("SELECT title FROM diary_group WHERE id="+Store.Q(group)).Rows[0][0].ToString()!="진동시험 준비 회의")
                throw new Exception("Meeting title did not survive reopening.");
            var saved=reopened.Run("SELECT body,depth FROM diary_bullet WHERE group_id="+Store.Q(group)+" ORDER BY position");
            if(saved.Rows.Count!=3||saved.Rows[0]["body"].ToString()!="진동시험 절차서 검토 12/3까지"||saved.Rows[1]["depth"].ToString()!="1"||
                saved.Rows[2]["body"].ToString()!="시험소에 센서 배치 확인")throw new Exception("Auto-save, paste or indentation did not persist.");
        }
        if(SuggestedDiaryDue("검토 12/3까지",date)!=new DateTime(2026,12,3)||
            SuggestedDiaryDue("검토 12/3",date)!=new DateTime(2026,12,3)||SuggestedDiaryDue("12/32",date)!=null)
            throw new Exception("Date suggestion mismatch.");
        string task=ConvertDiaryBullet(parent,null);
        var item=db.Run("SELECT title,p,due,participation,note FROM item WHERE id="+Store.Q(task)).Rows[0];
        if(item["title"].ToString()!="진동시험 절차서 검토 12/3까지"||item["p"].ToString()!="1"||
           item["due"].ToString()!=""||item["participation"].ToString()!="담당"||item["note"].ToString()!="")
            throw new Exception("Conversion persisted unexpected defaults.");
        bool duplicate=false;
        try{ConvertDiaryBullet(parent,null);}catch(InputNotice){duplicate=true;}
        if(!duplicate)throw new Exception("Duplicate task was created.");
        string child=DiaryBullets(group).Rows[1]["id"].ToString();
        db.Run("UPDATE diary_bullet SET body='수정된 경위' WHERE id="+Store.Q(child));
        if(!WorkDiaryContext(task).Contains("수정된 경위")||!DiaryBranchHasWork(parent))throw new Exception("Linked live context is missing.");
        string dated=ConvertDiaryBullet(child,SuggestedDiaryDue("12/3",date));
        if(db.Run("SELECT due FROM item WHERE id="+Store.Q(dated)).Rows[0][0].ToString()!="2026-12-03")
            throw new Exception("Confirmed date not saved.");
        VerifyDiaryLayout(date,group,parent);
        DeleteDiaryBullet(parent);
        tabs.SelectTab(0);projects.SelectedValue="0";RefreshView();
        if(WorkDiary(task)["deleted"].ToString()!="1"||!WorkDiaryContext(task).Contains("수정된 경위")||
           db.Run("SELECT 1 FROM item WHERE id IN("+task+","+dated+")").Rows.Count!=2||
           !grid.Rows.Cast<DataGridViewRow>().Any(row=>row.Cells["ID"].Value.ToString()==task))
            throw new Exception("Deleting a source removed its work or live origin.");
        Console.WriteLine("Diary autosave/reopen, multiline paste, indentation, conversion, duplicate guard, date confirmation and source deletion passed.");
    }

    void VerifyDiaryLayout(DateTime date,string group,string bullet){
        string output=Environment.GetEnvironmentVariable("NOTEBOOK_SCREENSHOTS");
        Exception failure=null;
        using(var regular=new Font("Malgun Gothic",10F))
        using(var enlarged=new Font("Malgun Gothic",12.5F))
        using(var timer=new Timer{Interval=120}){
            timer.Tick+=(sender,args)=>{
                var form=Application.OpenForms.OfType<DiaryWindow>().FirstOrDefault();
                if(form==null)return;
                timer.Stop();
                try{
                    form.Font=regular;
                    foreach(int percent in new[]{100,125}){
                        if(percent==125){
                            form.Scale(new SizeF(1.25F,1.25F));
                            form.Font=enlarged;
                        }
                        SizePreview(form);
                        var footer=Descendants(form).OfType<Label>().Single(label=>label.AccessibleName=="업무일지 입력 안내");
                        int textWidth=footer.ClientSize.Width-footer.Padding.Horizontal;
                        var needed=TextRenderer.MeasureText(footer.Text,footer.Font);
                        if(!footer.Text.Contains("Shift+Tab")||textWidth<needed.Width
                            ||footer.ClientSize.Height-footer.Padding.Vertical<needed.Height
                            ||!form.ClientRectangle.Contains(footer.Bounds))
                            throw new Exception("Diary footer is clipped at "+percent+"%.");
                        var buttons=Descendants(form).OfType<Button>().Where(b=>b.Text=="삭제"||b.Text=="업무 생성됨"||b.Text=="업무로").ToArray();
                        if(buttons.Length!=6||!buttons.Any(b=>b.Text=="업무 생성됨")||!buttons.Any(b=>b.Text=="업무로"))
                            throw new Exception("Diary test must contain both linked and unlinked rows.");
                        foreach(var button in buttons){
                            var preferred=button.GetPreferredSize(Size.Empty);
                            var inside=button.Parent.ClientRectangle;
                            if(!inside.Contains(button.Bounds)||button.Width<preferred.Width||button.Height<preferred.Height
                                ||!form.RectangleToScreen(form.ClientRectangle).Contains(button.RectangleToScreen(button.ClientRectangle)))
                                throw new Exception("Diary button is clipped at "+percent+"%: "+button.Text+" "+button.Size+" needs "+preferred);
                        }
                        if(!String.IsNullOrEmpty(output))CaptureDiary(form,output,"diary-"+percent+".png");
                    }
                }catch(Exception error){failure=error;}
                finally{form.Close();}
            };
            timer.Start();
            OpenDiary(date,group,bullet);
        }
        if(failure!=null)throw failure;
        Console.WriteLine("Diary footer and linked/unlinked row buttons fit at 1280x800 with 100% and simulated 125% Windows scaling.");
    }

    internal void VerifyZipRegistrationView(){
        const string model="진동시험 치구 모델";
        string source=Path.Combine(root,model+".zip");
        using(var zip=new ZipArchive(File.Create(source),ZipArchiveMode.Create))
        using(var contents=new StreamWriter(zip.CreateEntry("example-model.txt").Open()))contents.Write("Example model data");

        projects.SelectedValue="1";
        fileView="파일·버전";
        tabs.SelectTab(4);
        RefreshView();
        string caption="설계 검토 / 프로젝트 파일 · "+Path.GetFileName(source);
        bool opened=false;
        Exception failure=null;
        using(var timer=new Timer{Interval=100}){
            timer.Tick+=(sender,args)=>{
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(form=>form.Text==caption);
                if(dialog==null)return;
                timer.Stop();
                opened=true;
                try{
                    Descendants(dialog).OfType<ComboBox>().Single(box=>box.Items.Contains("CAD 모델·패키지")).SelectedItem="CAD 모델·패키지";
                    var inputs=Descendants(dialog).OfType<TextBox>().ToArray();
                    inputs[1].Text="A";
                    inputs[2].Text="초도 설계 모델 보관";
                    Descendants(dialog).OfType<Button>().Single(button=>button.Text=="확인").PerformClick();
                }catch(Exception error){failure=error;dialog.Close();}
            };
            timer.Start();
            var payload=new DataObject(DataFormats.FileDrop,new[]{source});
            var target=grid.PointToScreen(new Point(10,10));
            typeof(Control).GetMethod("OnDragDrop",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)
                .Invoke(grid,new object[]{new DragEventArgs(payload,0,target.X,target.Y,DragDropEffects.Copy,DragDropEffects.Copy)});
        }
        if(failure!=null)throw failure;
        if(!opened)throw new Exception("Dropping the ZIP did not open file registration.");
        var row=grid.Rows.Cast<DataGridViewRow>().Single(r=>Convert.ToString(r.Cells["문서"].Value)==model);
        var stored=db.Run("SELECT path FROM ver WHERE id="+Store.Q(row.Cells["ID"].Value.ToString())).Rows[0][0].ToString();
        if(Convert.ToString(row.Cells["파일형식"].Value)!="ZIP"||Convert.ToString(row.Cells["버전"].Value)!="V001"
            ||Convert.ToString(row.Cells["개정"].Value)!="A"||!File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(Abs(stored))))
            throw new Exception("The ZIP did not appear in Files as the first revision or its contents changed.");
        string output=Environment.GetEnvironmentVariable("NOTEBOOK_SCREENSHOTS");
        if(!String.IsNullOrEmpty(output)){
            Directory.CreateDirectory(output);
            grid.CurrentCell=row.Cells["문서"];
            CaptureDiary(this,output,"file-zip-registration.png");
        }
        projects.SelectedValue="0";
        Console.WriteLine("ZIP drop registered V001 and preserved the original bytes; Files grid shows the ZIP and revision.");
    }

    static void SizePreview(Form form){
        if(!SetWindowPos(form.Handle,IntPtr.Zero,0,0,1280,800,0x0416)||form.Width!=1280||form.Height!=800)
            throw new Exception("Preview needs a 1280x800 window.");
        form.PerformLayout();
    }

    static void CaptureDiary(Form form,string output,string name){
        SizePreview(form);
        using(var image=new Bitmap(form.Width,form.Height)){
            form.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
            image.Save(Path.Combine(output,name),ImageFormat.Png);
        }
    }

    internal void VerifyDiarySearch(){
        var date=new DateTime(2026,12,7);
        string project=db.Run("SELECT id FROM project WHERE name='Smoke'").Rows[0][0].ToString();
        string group=NewDiaryGroup(date,"1","시험 결과 검토");
        string projectYear=date.Year.ToString();
        SaveProject(project,"Smoke","TRR-02",projectYear);
        string projectLabel=projectYear+" · TRR-02 · Smoke";
        const string meetingTitle="진동시험 센서 배치 회의";
        string other=NewDiaryGroup(date.AddDays(-2),project,meetingTitle);
        string matched=DiaryBullets(other).Rows[0]["id"].ToString();
        db.Run("UPDATE diary_bullet SET body='시험 80A 센서 A1B' WHERE group_id="+Store.Q(group));
        db.Run("UPDATE diary_bullet SET body='시험 80% 센서 A_B' WHERE id="+Store.Q(matched));
        InsertDiaryBullet(other,1,1,"센서 예비 채널 A_B");
        string deleted=InsertDiaryBullet(other,2,0,"삭제된 A_B 80%");
        DeleteDiaryBullet(deleted);
        if(SearchDiaryBullets("%","0").Rows.Count!=1||SearchDiaryBullets("_","0").Rows.Count!=2
            ||SearchDiaryBullets("A_B","1").Rows.Count!=0||SearchDiaryBullets("a_b",project).Rows.Count!=2
            ||SearchDiaryBullets("80%",project).Rows[0]["bullet_id"].ToString()!=matched
            ||SearchDiaryBullets("센서","0").Rows[0]["group_id"].ToString()!=group)
            throw new Exception("Literal %, _, case, project scope, deleted bullets, or dates matched incorrectly.");

        string output=Environment.GetEnvironmentVariable("NOTEBOOK_SCREENSHOTS");
        Exception failure=null;
        bool navigated=false;
        using(var timer=new Timer{Interval=120})
        using(var searchTimer=new Timer{Interval=120}){
            timer.Tick+=(sender,args)=>{
                var diary=Application.OpenForms.Cast<Form>().FirstOrDefault(form=>form.Text=="업무일지");
                if(diary==null)return;
                timer.Stop();
                try{
                    searchTimer.Start();
                    Descendants(diary).OfType<Button>().Single(button=>button.Text=="불렛 검색").PerformClick();
                    var editor=Descendants(diary).OfType<DiaryText>().First();
                    navigated=editor.Text=="시험 80% 센서 A_B"&&editor.Focused;
                }catch(Exception error){failure=error;}
                finally{diary.Close();}
            };
            searchTimer.Tick+=(sender,args)=>{
                var search=Application.OpenForms.Cast<Form>().FirstOrDefault(form=>form.Text=="불렛 검색");
                if(search==null)return;
                searchTimer.Stop();
                try{
                    Descendants(search).OfType<TextBox>().Single(control=>control.AccessibleName=="검색어").Text="A_B";
                    Descendants(search).OfType<Button>().Single(button=>button.Text=="검색").PerformClick();
                    var results=Descendants(search).OfType<DataGridView>().Single();
                    if(results.Rows.Count!=2||results.Rows.Cast<DataGridViewRow>().Any(row=>Convert.ToString(row.Cells["묶음"].Value)!=meetingTitle))
                        throw new Exception("Named diary groups must show their meeting title in the search results.");
                    if(!String.IsNullOrEmpty(output))CaptureDiary(search,output,"업무일지-불렛검색.png");
                    Descendants(search).OfType<TextBox>().Single(control=>control.AccessibleName=="검색어").Text="trr-02";
                    Descendants(search).OfType<Button>().Single(button=>button.Text=="검색").PerformClick();
                    if(results.Rows.Count!=2||results.Rows.Cast<DataGridViewRow>().Any(row=>Convert.ToString(row.Cells["프로젝트"].Value)!=projectLabel))
                        throw new Exception("Diary search must find the project code and show the full label.");
                    if(!String.IsNullOrEmpty(output))CaptureDiary(search,output,"project-diary-search.png");
                    results.Rows[0].Selected=true;
                    Descendants(search).OfType<Button>().Single(button=>button.Text=="불렛 열기").PerformClick();
                }catch(Exception error){failure=error;search.Close();}
            };
            timer.Start();
            OpenDiary(date,group);
        }
        if(failure!=null)throw failure;
        if(!navigated)throw new Exception("Search did not navigate to the original date and bullet.");
        Console.WriteLine("Meeting title appears in the search grid; literal %, _ and cross-date search navigation passed.");
    }

    static System.Collections.Generic.IEnumerable<Control> Descendants(Control root){
        foreach(Control control in root.Controls){
            yield return control;
            foreach(var child in Descendants(control))yield return child;
        }
    }

    void RestoreTodayRecord(string kind){
        Exception failure=null;
        using(var timer=new Timer{Interval=100}){
            timer.Tick+=(sender,args)=>{
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(form=>form.Text=="복원할 기록");
                if(dialog==null)return;
                timer.Stop();
                try{
                    var children=dialog.Controls.OfType<FlowLayoutPanel>().SelectMany(panel=>panel.Controls.Cast<Control>()).ToArray();
                    var combo=children.OfType<ComboBox>().Single();
                    string id=kind=="업무"?"1":kind=="업무일지"?"2":"3";
                    combo.SelectedItem=combo.Items.Cast<string>().Single(choice=>choice.StartsWith(id+" · ")&&choice.Contains(" / "+kind+" / "));
                    children.OfType<Button>().Single(button=>button.Text=="확인").PerformClick();
                }catch(Exception error){failure=error;dialog.Close();}
            };
            timer.Start();
            RestoreRecord(false);
        }
        if(failure!=null)throw failure;
        if(db.Run("SELECT 1 FROM item WHERE archived=1 AND kind="+Store.Q(kind)+" AND id BETWEEN 1 AND 3").Rows.Count!=0)throw new Exception("Restore did not persist: "+kind);
    }

    internal void VerifyParticipation(){
        Console.WriteLine("Starting participation editor checks.");
        DriveTaskEditor(false,"지원 업무",false,"지원",true);
        DriveTaskEditor(false,"기한 없는 참고",false,"참고",false);
        DriveTaskEditor(false,"기한 있는 참고",false,"참고",true);
        DriveTaskEditor(false,"완료한 참고",false,"참고",false);
        string yesterday=Store.Q(DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"));
        db.Run("UPDATE item SET start="+yesterday+",due="+yesterday+" WHERE title IN('지원 업무','기한 있는 참고')");
        db.Run("UPDATE item SET status='완료' WHERE title='완료한 참고'");
        RefreshView();
        foreach(string role in new[]{"담당","지원","참고"}){
            if(!grid.Rows.Cast<DataGridViewRow>().Any(row=>Convert.ToString(row.Cells["참여구분"].Value)==role))throw new Exception("Participation missing in schedule: "+role);
        }
        var datedReference=db.Run("SELECT id FROM item WHERE title='기한 없는 참고'").Rows[0][0].ToString();
        DriveTaskEditor(true,"기한 없는 참고 수정",false,null,false,datedReference);
        if(db.Run("SELECT 1 FROM item WHERE id="+Store.Q(datedReference)+" AND participation='참고' AND due='' AND title='기한 없는 참고 수정'").Rows.Count!=1)throw new Exception("Editing reset participation or optional due date.");
        anchor=DateTime.Today.AddDays(-2);
        var gantt=GanttRows().Rows.Cast<DataRow>().ToArray();
        if(gantt.Any(row=>row["title"].ToString().StartsWith("기한 없는 참고"))||
           !gantt.Any(row=>row["title"].ToString()=="기한 있는 참고"&&row["participation"].ToString()=="참고")||
           !gantt.Any(row=>row["title"].ToString()=="지원 업무"&&row["participation"].ToString()=="지원"))throw new Exception("Gantt participation rows incorrect.");
        tabs.SelectTab(0);
        if(!referenceGrid.Visible||referenceGrid.Rows.Count!=2||referenceGrid.Rows.Cast<DataGridViewRow>().Any(row=>row.Cells["제목"].Value.ToString()=="완료한 참고"))throw new Exception("Reference notes section incorrect.");
        if(grid.Rows.Cast<DataGridViewRow>().Any(row=>Convert.ToString(row.Cells["참여구분"].Value)=="참고"))throw new Exception("Reference tasks appeared in the main Today list.");
        var support=grid.Rows.Cast<DataGridViewRow>().Single(row=>row.Cells["제목"].Value.ToString()=="지원 업무");
        if(support.Cells["마감"].Value.ToString()!="지연")throw new Exception("Overdue support work not marked overdue.");
        scheduleView="업무";tabs.SelectTab(1);
        var reference=grid.Rows.Cast<DataGridViewRow>().Single(row=>row.Cells["제목"].Value.ToString()=="기한 있는 참고");
        if(reference.Cells["마감"].Value.ToString()!="")throw new Exception("Reference marked overdue in schedule.");
        Console.WriteLine("Participation defaults, add/edit, optional deadline, Today notes, schedule and Gantt passed.");
    }

    void DriveTaskEditor(bool existing,string title,bool choosePredecessor,string role=null,bool hasDue=true,string selectedId=null){
        Exception failure=null;
        bool opened=false;
        using(var timer=new Timer{Interval=100}){
            timer.Tick+=(s,e)=>{
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f!=this&&f.Text==(existing?"업무 수정":"업무 추가"));
                if(dialog==null)return;
                timer.Stop();opened=true;
                try{
                    ((TextBox)dialog.Controls.Find("taskTitle",true).Single()).Text=title;
                    var participation=(ComboBox)dialog.Controls.Find("taskParticipation",true).Single();
                    var due=(DateTimePicker)dialog.Controls.Find("taskDue",true).Single();
                    if(role!=null){
                        if(!participation.Visible)throw new Exception("Participation selection is hidden.");
                        participation.SelectedItem=role;
                        if(role=="참고"){if(!due.ShowCheckBox)throw new Exception("Reference date is not optional.");due.Checked=hasDue;}
                    }else if(selectedId!=null&&(participation.Text!="참고"||due.Checked)){
                        throw new Exception("Existing reference values did not load.");
                    }
                    if(choosePredecessor)((ComboBox)dialog.Controls.Find("taskPredecessor",true).Single()).SelectedIndex=1;
                    ((Button)dialog.Controls.Find("saveTask",true).Single()).PerformClick();
                }catch(Exception error){failure=error;dialog.Close();}
            };
            timer.Start();
            EditItem(existing,null,selectedId);
        }
        if(failure!=null)throw failure;
        if(!opened)throw new Exception("Task editor was not shown.");
    }
}
