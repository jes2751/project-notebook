using System;
using System.Data;
using System.IO;
using System.IO.Compression;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

class Smoke {
    [STAThread] static int Main(){
        string folder=Path.Combine(Path.GetTempPath(),"project-notebook-smoke-"+Guid.NewGuid().ToString("N"));
        int failures=0;
        try{
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Directory.CreateDirectory(folder);
            CreateLegacyDatabase(folder);
            using(var book=new Book(folder)){
                book.Shown+=(s,e)=>book.BeginInvoke(new Action(()=>{
                    try{
                        book.VerifyLegacyAndRestore(folder);
                        book.SmokeTaskEditor();
                        book.CaptureViews();
                        Console.WriteLine("Task add and edit passed.");
                    }
                    catch(Exception error){Console.Error.WriteLine(error);failures++;}
                    finally{book.Close();}
                }));
                Application.Run(book);
            }
        }catch(Exception error){Console.Error.WriteLine(error);failures++;}
        finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
        return failures;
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
    internal void SmokeTaskEditor(){
        db.Run("INSERT INTO project(name) VALUES('Smoke')");
        LoadProjects();
        string projectId=db.Run("SELECT id FROM project WHERE name='Smoke'").Rows[0][0].ToString();
        projects.SelectedValue=projectId;
#if STAGE1
        tabs.SelectTab(tabs.TabPages.Cast<TabPage>().Single(t=>t.Text=="업무"));
#else
        scheduleView="업무";tabs.SelectTab(tabs.TabPages.Cast<TabPage>().Single(t=>t.Text=="일정"));
#endif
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
        if(db.Run("SELECT 1 FROM item WHERE title='열해석 검토' AND archived=0").Rows.Count!=1)throw new Exception("Legacy row missing");
        if(File.ReadAllText(Abs("attachments/legacy.txt"))!="v1.4.0 attachment")throw new Exception("Legacy attachment changed");
        string near=Store.Q(DateTime.Today.AddDays(7).ToString("yyyy-MM-dd")),far=Store.Q(DateTime.Today.AddDays(8).ToString("yyyy-MM-dd"));
        db.Run("UPDATE item SET review_needed=1,due="+Store.Q(DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"))+" WHERE id=1");
        db.Run("INSERT INTO item(p,kind,title,due,status) VALUES(1,'업무','7일 이내 업무',"+near+",'예정'),(1,'업무','8일 이후 업무',"+far+",'예정')");
        db.Run("INSERT INTO deliverable(id,p,title,stage,scope,target,status) VALUES(1,1,'조립 검토서','CDR','하우징',"+near+",'검토 중'),(2,1,'8일 이후 산출물','TRR','하우징',"+far+",'예정')");
        for(int id=1;id<=3;id++){
            SetArchived("item",id.ToString(),true);
            if(db.Run("SELECT 1 FROM item WHERE archived=1 AND id="+id).Rows.Count!=1)throw new Exception("Archive did not hide item");
            SetArchived("item",id.ToString(),false);
        }
        SetArchived("deliverable","1",true);
        SetArchived("deliverable","1",false);
        if(db.Run("SELECT 1 FROM item i JOIN link l ON l.i=i.id JOIN history h ON h.i=i.id WHERE i.archived=0").Rows.Count!=3)throw new Exception("Restore lost links or history");
        RefreshView();
        if(grid.Rows.Count!=2||summaryDeliverables.Rows.Count!=1)throw new Exception("Summary deadlines do not use the same date window");
        Console.WriteLine("v1.4.0 migration, archive and restore, due-date boundaries passed.");
        Directory.CreateDirectory(Path.Combine(folder,"backups"));
        string backup=Path.Combine(folder,"backups","project-notebook-"+Today+".zip");
        string older=Path.Combine(folder,"backups","project-notebook-"+DateTime.Today.AddDays(-7).ToString("yyyy-MM-dd")+".zip");
        File.WriteAllText(older,"old snapshot");
        db.Run("DELETE FROM ver WHERE id=2");
        DailyBackup();
        db.Run("UPDATE item SET note='same day update' WHERE id=1");
        db.Run("INSERT INTO ver(id,d,n,path,ready) VALUES(2,1,2,'attachments/missing.txt',1)");
        string[] missing;
        string cleanup;
        WriteBackup(out missing,out cleanup);
        if(cleanup!="")throw new Exception(cleanup);
        if(missing.Length!=1||File.Exists(older)||Directory.GetFiles(Path.Combine(folder,"backups"),"*.zip").Length!=1)throw new Exception("Backup retention or missing-file notice failed");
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
        foreach(TabPage page in tabs.TabPages){
            tabs.SelectTab(page);
            Application.DoEvents();
            using(var screenshot=new Bitmap(Width,Height)){
                DrawToBitmap(screenshot,new Rectangle(Point.Empty,screenshot.Size));
                screenshot.Save(Path.Combine(output,page.Text+".png"),ImageFormat.Png);
            }
        }
    }

    void DriveTaskEditor(bool existing,string title,bool choosePredecessor){
        Exception failure=null;
        bool opened=false;
        using(var timer=new Timer{Interval=100}){
            timer.Tick+=(s,e)=>{
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f!=this&&f.Text==(existing?"업무 수정":"업무 추가"));
                if(dialog==null)return;
                timer.Stop();opened=true;
                try{
                    ((TextBox)dialog.Controls.Find("taskTitle",true).Single()).Text=title;
                    if(choosePredecessor)((ComboBox)dialog.Controls.Find("taskPredecessor",true).Single()).SelectedIndex=1;
                    ((Button)dialog.Controls.Find("saveTask",true).Single()).PerformClick();
                }catch(Exception error){failure=error;dialog.Close();}
            };
            timer.Start();
            EditItem(existing);
        }
        if(failure!=null)throw failure;
        if(!opened)throw new Exception("Task editor was not shown.");
    }
}
