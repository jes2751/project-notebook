using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Windows.Forms;

class Smoke {
    [STAThread] static int Main(){
        string folder=Path.Combine(Path.GetTempPath(),"project-notebook-smoke-"+Guid.NewGuid().ToString("N"));
        int failures=0;
        try{
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using(var book=new Book(folder)){
                book.Shown+=(s,e)=>book.BeginInvoke(new Action(()=>{
                    try{book.SmokeTaskEditor();Console.WriteLine("Task add and edit passed.");}
                    catch(Exception error){Console.Error.WriteLine(error);failures++;}
                    finally{book.Close();}
                }));
                Application.Run(book);
            }
        }catch(Exception error){Console.Error.WriteLine(error);failures++;}
        finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
        return failures;
    }
}

partial class Book {
    internal void SmokeTaskEditor(){
        db.Run("INSERT INTO project(name) VALUES('Smoke')");
        LoadProjects();
        string projectId=db.Run("SELECT id FROM project WHERE name='Smoke'").Rows[0][0].ToString();
        projects.SelectedValue=projectId;
        tabs.SelectTab(tabs.TabPages.Cast<TabPage>().Single(t=>t.Text=="업무"));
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
