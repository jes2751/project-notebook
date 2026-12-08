using System;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

partial class Book {
    const string ProjectLabel="(COALESCE(CAST(p.project_year AS TEXT)||' · ','')"
        +"||CASE WHEN p.project_code='' THEN '' ELSE p.project_code||' · ' END"
        +"||COALESCE(p.archived_name,p.name))";
    const string ProjectOrder=" ORDER BY p.project_year IS NULL,p.project_year DESC,p.name COLLATE NOCASE,p.id";
    const string DuplicateProjectName="이미 있는 프로젝트명입니다. 연도를 붙여 구분하세요";
    const string DuplicateProjectCode="같은 연도에 이미 등록된 프로젝트 코드입니다.";
    const string NoProjectYear="none";
    readonly ComboBox projectYears=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,
        AccessibleName="프로젝트 연도 필터",Width=115};
    string ProjectYear {get{return projectYears.SelectedValue as string??"";}}

    static string ProjectYearFilter(string year){
        if(year=="")return "";
        return year==NoProjectYear?" AND p.project_year IS NULL":" AND p.project_year="+Store.Q(year);
    }

    static string ProjectLabelMatch(string query){
        return "instr(lower("+ProjectLabel+"),lower("+Store.Q(query.Trim())+"))>0";
    }

    DataTable ProjectChoices(bool all=false,bool includeArchived=false,string year="",string current=null){
        string sql="SELECT CAST(p.id AS TEXT) AS id,"+ProjectLabel+" AS name FROM project p WHERE ";
        string filter=includeArchived?"1=1":"(p.archived=0"+ProjectYearFilter(year)+")";
        if(current!=null)filter+=" OR p.id="+Store.Q(current);
        var rows=db.Run(sql+filter+ProjectOrder);
        if(rows.Columns.Count==0){rows.Columns.Add("id");rows.Columns.Add("name");}
        if(all){
            var first=rows.NewRow();first["id"]="0";first["name"]="전체 프로젝트";rows.Rows.InsertAt(first,0);
        }
        return rows;
    }

    DataTable ProjectYearChoices(){
        var years=db.Run("SELECT DISTINCT CAST(project_year AS TEXT) AS id,CAST(project_year AS TEXT) AS name "
            +"FROM project WHERE archived=0 AND project_year IS NOT NULL ORDER BY project_year DESC");
        if(years.Columns.Count==0){years.Columns.Add("id");years.Columns.Add("name");}
        var all=years.NewRow();all["id"]="";all["name"]="전체 연도";years.Rows.InsertAt(all,0);
        if(db.Run("SELECT 1 FROM project WHERE archived=0 AND project_year IS NULL LIMIT 1").Rows.Count>0)
            years.Rows.Add(NoProjectYear,"연도 없음");
        return years;
    }

    void ConfigureProjectYear(FlowLayoutPanel top){
        projectYears.Margin=new Padding(3,5,7,3);
        var yearLabel=new Label{Text="연도",AutoSize=true,Padding=new Padding(0,5,0,0)};
        int projectLabelIndex=top.Controls.GetChildIndex(projects)-1;
        top.Controls.Add(yearLabel);
        top.Controls.Add(projectYears);
        top.Controls.SetChildIndex(yearLabel,projectLabelIndex);
        top.Controls.SetChildIndex(projectYears,projectLabelIndex+1);
        projectYears.SelectedValueChanged+=(sender,args)=>{
            if(!refreshing)Guard(()=>{BindProjects(Project);RefreshView();});
        };
    }

    void BindProjects(string selected){
        bool previous=refreshing;refreshing=true;
        try{
            projects.DisplayMember="name";projects.ValueMember="id";
            projects.DataSource=ProjectChoices(true,year:ProjectYear);
            projects.SelectedValue=selected;
            if(projects.SelectedIndex<0)projects.SelectedIndex=0;
        }finally{refreshing=previous;}
    }

    void LoadProjects(){
        string old=Project,year=ProjectYear;
        refreshing=true;
        try{
            projectYears.DisplayMember="name";projectYears.ValueMember="id";
            projectYears.DataSource=ProjectYearChoices();
            projectYears.SelectedValue=year;
            if(projectYears.SelectedIndex<0)projectYears.SelectedIndex=0;
            BindProjects(old);
        }finally{refreshing=false;}
    }

    void SelectSavedProject(string id){
        LoadProjects();
        if(!ProjectChoices(year:ProjectYear).Rows.Cast<DataRow>().Any(row=>row["id"].ToString()==id))
            projectYears.SelectedIndex=0;
        projects.SelectedValue=id;
        RefreshView();
    }

    string Pid(){
        if(Project!="0")return Project;
        var projectsForYear=ProjectChoices(year:ProjectYear);
        if(projectsForYear.Rows.Count==0){
            MessageBox.Show(this,"선택한 연도에 프로젝트가 없습니다.","프로젝트 선택");
            return null;
        }
        var answer=Ask("프로젝트 선택",new[]{"프로젝트"},new[]{""},projectChoices:projectsForYear);
        return answer==null?null:answer["프로젝트"];
    }

    void NewProject(){EditProject(null);}

    void EditProject(string id){
        string[] fields={"프로젝트명","프로젝트 코드","연도"};
        string[] values={"","",""};
        if(id!=null){
            var row=db.Run("SELECT name,project_code,project_year FROM project WHERE id="+Store.Q(id)).Rows[0];
            values=new[]{row[0].ToString(),row[1].ToString(),row[2].ToString()};
        }
        string saved=null;
        var answer=Ask(id==null?"프로젝트 추가":"프로젝트 수정",fields,values,apply:entry=>{
            saved=SaveProject(id,entry[fields[0]],entry[fields[1]],entry[fields[2]]);
        },compactOwner:this);
        if(answer!=null)SelectSavedProject(saved);
    }

    string SaveProject(string id,string name,string code,string year){
        name=name.Trim();code=code.Trim();year=year.Trim();
        Need(name);
        int upper=DateTime.Today.Year+5;
        int number;
        if(year!=""&&(year.Length!=4||year.Any(c=>c<'0'||c>'9')||!Int32.TryParse(year,out number)||number<2010||number>upper))
            throw new InputNotice("연도는 2010부터 "+upper+"까지 4자리 숫자로 입력하세요. 연도 없이 등록하려면 비워 두세요.");
        if(name.IndexOf('\0')>=0||code.IndexOf('\0')>=0)throw new InputNotice("프로젝트명과 코드에 사용할 수 없는 문자가 있습니다.");
        db.Transaction(()=>{
            var existing=OtherProjects(id);
            if(existing.Any(row=>String.Equals(row["name"].ToString().Trim(),name,StringComparison.OrdinalIgnoreCase)))
                throw new InputNotice(DuplicateProjectName);
            CheckProjectCode(existing,code,year);
            string yearSql=year==""?"NULL":Store.Q(year);
            if(id==null){
                db.Run("INSERT INTO project(name,project_code,project_year) VALUES("+Store.Q(name)+","+Store.Q(code)+","+yearSql+")");
                id=db.Run("SELECT last_insert_rowid()").Rows[0][0].ToString();
            }else{
                db.Run("UPDATE project SET name="+Store.Q(name)+",project_code="+Store.Q(code)+",project_year="+yearSql+" WHERE id="+Store.Q(id));
            }
        });
        return id;
    }

    DataRow[] OtherProjects(string id){
        return db.Run("SELECT name,project_code,project_year FROM project WHERE archived=0 AND id<>"+Store.Q(id??"0"))
            .Rows.Cast<DataRow>().ToArray();
    }

    static void CheckProjectCode(DataRow[] existing,string code,string year){
        if(code!=""&&existing.Any(row=>row["project_year"].ToString()==year
            &&String.Equals(row["project_code"].ToString().Trim(),code,StringComparison.OrdinalIgnoreCase)))
            throw new InputNotice(DuplicateProjectCode);
    }
}
