using System;
using System.Data;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

partial class Book {
    sealed class PredecessorOption {
        public readonly string Id;
        readonly string label;
        public PredecessorOption(string id,string label){Id=id;this.label=label;}
        public override string ToString(){return label;}
    }

    Dictionary<string,string> TaskForm(string kind,bool editing,ref string pid,string current,string[] keys,string[] values,string[] states){
        using(var form=new Form{Text=kind+(editing?" 수정":" 추가"),Font=Font,StartPosition=FormStartPosition.CenterParent,Size=new Size(680,690),MinimumSize=new Size(490,420),KeyPreview=true}){
            var body=new Panel{Dock=DockStyle.Fill,AutoScroll=true,Padding=new Padding(18)};
            var rows=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,GrowStyle=TableLayoutPanelGrowStyle.AddRows};
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,120));rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            body.Controls.Add(rows);
            Action<string,Control> add=(name,c)=>{int i=rows.RowCount++;rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));rows.Controls.Add(new Label{Text=name,AutoSize=true,Padding=new Padding(0,6,0,0)},0,i);c.Dock=DockStyle.Top;c.Margin=new Padding(3,3,3,7);rows.Controls.Add(c,1,i);};
            var pick=new ComboBox{Name="taskProject",DropDownStyle=ComboBoxStyle.DropDownList,Enabled=!editing,DisplayMember="name",ValueMember="id"};
            pick.DataSource=editing?ProjectChoices(current:pid):ProjectChoices(year:ProjectYear);add("프로젝트",pick);
            var title=new TextBox{Name="taskTitle",Text=values[0]};add("제목 *",title);
            var note=new TextBox{Multiline=true,AcceptsReturn=true,ScrollBars=ScrollBars.Vertical,Height=95,Text=values[8]};add(kind=="업무일지"?"수행 내용":"내용 · 다음 조치",note);
            Func<string,DateTimePicker> date=v=>new DateTimePicker{Format=DateTimePickerFormat.Custom,CustomFormat="yyyy-MM-dd",Value=String.IsNullOrEmpty(v)?DateTime.Today:DateTime.Parse(v)};
            Func<string[],string,ComboBox> combo=(opts,v)=>{var c=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};c.Items.AddRange(opts);c.SelectedItem=v;if(c.SelectedIndex<0)c.SelectedIndex=0;return c;};
            var participation=combo(new[]{"담당","지원","참고"},values[11]);participation.Name="taskParticipation";
            if(kind=="업무")add("참여 구분",participation);
            var first=date(values[3]);var last=date(values[4]);last.Name="taskDue";
            Action applyDue=()=>{
                bool optional=kind=="업무"&&(participation.Text=="참고"||(current!=null&&WorkDiary(current)!=null));
                last.ShowCheckBox=optional;
                last.Checked=!optional||(editing&&values[4]!="");
            };
            applyDue();
            participation.SelectedIndexChanged+=(s,e)=>applyDue();
            add("시작일",first);add("마감일",last);
            first.ValueChanged+=(s,e)=>{if((!last.ShowCheckBox||last.Checked)&&last.Value.Date<first.Value.Date)last.Value=first.Value.Date;};
            var status=combo(states,values[5]);add("상태",status);
            if(current!=null&&WorkDiary(current)!=null){
                var source=new FlowLayoutPanel{AutoSize=true};
                Button(source,"출처 일지 열기",()=>OpenWorkDiary(current));
                add("출처",source);
                var context=new TextBox{Text=WorkDiaryContext(current),ReadOnly=true,Multiline=true,Height=64,ScrollBars=ScrollBars.Vertical};
                add("경위 메모",context);
                form.Activated+=(sender,args)=>context.Text=WorkDiaryContext(current);
            }
            var reviewNeeded=new CheckBox{Text="검토 또는 확인이 필요함",Checked=values[9]=="1",AutoSize=true};
            var predecessor=new ComboBox{Name="taskPredecessor",DropDownStyle=ComboBoxStyle.DropDownList};
            Func<string> predecessorId=()=>{
                var selection=predecessor.SelectedItem as PredecessorOption;
                return selection==null?"":selection.Id;
            };
            Action loadPredecessors=()=>{
                string previous=editing?values[10]:predecessorId();
                predecessor.BeginUpdate();
                try{
                    predecessor.Items.Clear();
                    predecessor.Items.Add(new PredecessorOption("","없음"));
                    int selected=0;
                    foreach(DataRow row in PredecessorChoices(Convert.ToString(pick.SelectedValue),current).Rows){
                        string id=row["id"].ToString();
                        if(id==previous)selected=predecessor.Items.Count;
                        predecessor.Items.Add(new PredecessorOption(id,row["name"].ToString()));
                    }
                    predecessor.SelectedIndex=selected;
                }finally{predecessor.EndUpdate();}
            };
            if(kind=="업무"){
                add("확인 필요",reviewNeeded);add("선행 작업",predecessor);
                pick.SelectedValueChanged+=(sender,args)=>loadPredecessors();
            }
            var more=new CheckBox{Text="단계·조립체·담당·우선순위",AutoSize=true,Checked=editing};add("상세 항목",more);
            int boundary=rows.RowCount;
            var stage=combo(new[]{"SRR","PDR","CDR","TRR","기타"},values[1]);var scope=new TextBox{Text=values[2]};var owner=new TextBox{Text=values[6]};var priority=combo(new[]{"높음","보통","낮음"},values[7]);
            add("검토 단계",stage);add("조립체 / 산출물",scope);add("담당",owner);add("우선순위",priority);
            Action toggle=()=>{foreach(Control c in rows.Controls)if(rows.GetRow(c)>=boundary)c.Visible=more.Checked;};more.CheckedChanged+=(s,e)=>toggle();toggle();
            var foot=new FlowLayoutPanel{Dock=DockStyle.Bottom,FlowDirection=FlowDirection.RightToLeft,Height=52,Padding=new Padding(8)};var save=new Button{Name="saveTask",Text="저장 (Ctrl+Enter)",AutoSize=true};var cancel=new Button{Text="취소",DialogResult=DialogResult.Cancel};foot.Controls.Add(save);foot.Controls.Add(cancel);form.CancelButton=cancel;
            save.Click+=(s,e)=>{if(pick.SelectedValue==null){MessageBox.Show(form,"등록할 프로젝트를 선택하세요.");pick.Focus();return;}if(String.IsNullOrWhiteSpace(title.Text)){title.Focus();MessageBox.Show(form,"업무 제목을 입력하세요.");return;}if((!last.ShowCheckBox||last.Checked)&&last.Value.Date<first.Value.Date){last.Focus();MessageBox.Show(form,"마감일을 시작일 이후로 지정하세요.");return;}if(kind=="업무"&&!ValidPredecessor(pick.SelectedValue.ToString(),current,predecessorId())){MessageBox.Show(form,"선행 작업은 같은 프로젝트의 업무를 선택해야 하며, 순환 관계를 만들 수 없습니다.");predecessor.Focus();return;}form.DialogResult=DialogResult.OK;};
            form.KeyDown+=(s,e)=>{if(e.Control&&e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;save.PerformClick();}};
            form.Controls.Add(body);form.Controls.Add(foot);string initial=pid;form.Shown+=(s,e)=>{if(initial!="0")pick.SelectedValue=initial;else if(pick.Items.Count>1)pick.SelectedIndex=-1;if(kind=="업무")loadPredecessors();if(pick.SelectedIndex<0)pick.Focus();else{title.Focus();title.SelectAll();}};if(form.ShowDialog(this)!=DialogResult.OK)return null;pid=pick.SelectedValue.ToString();
            string[] result={title.Text.Trim(),stage.Text,scope.Text.Trim(),first.Value.ToString("yyyy-MM-dd"),last.ShowCheckBox&&!last.Checked?"":last.Value.ToString("yyyy-MM-dd"),status.Text,owner.Text.Trim(),priority.Text,note.Text.Trim(),reviewNeeded.Checked?"1":"0",predecessorId(),kind=="업무"?participation.Text:"담당"};var mapped=new Dictionary<string,string>();for(int i=0;i<keys.Length;i++)mapped[keys[i]]=result[i];return mapped;
        }
    }
}
