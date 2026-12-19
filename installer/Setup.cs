using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using System.Reflection;
using System.IO;
using System.Security.Principal;
using System.Threading;

[assembly:AssemblyTitle("Skydive Windows MCP Setup")]
[assembly:AssemblyCompany("kxbinger-tech")]
[assembly:AssemblyDescription("Per-user Windows desktop bridge for Codex")]
[assembly:AssemblyVersion("1.3.0.0")]
[assembly:AssemblyFileVersion("1.3.0.0")]

namespace SkydiveSetup {
    internal sealed class SetupForm : Form {
        const string CheckText="只用 skydive_status 检查 Skydive 桌面桥接状态，告诉我版本和可用性。不要操作桌面，也不要执行自测。";
        readonly Installation app;
        readonly Label heading, detail, result;
        readonly CheckBox consent;
        readonly Button action, check, copy;
        static Color Ink=Color.FromArgb(23,43,56);
        static Color Muted=Color.FromArgb(68,88,104);
        static Color Accent=Color.FromArgb(0,111,100);
        static Font Face(float n,bool bold=false){
            return new Font("Microsoft YaHei UI",n,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Point);
        }
        Label L(string text,int x,int y,int width,int height,float size,Color color,bool bold=false){
            var v=new Label{Text=text,Left=x,Top=y,Width=width,Height=height,Font=Face(size,bold),
                ForeColor=color,BackColor=Color.Transparent,UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft};
            Controls.Add(v);return v;
        }
        Button B(string text,int x,int y,int width,bool primary){
            var b=new Button{Text=text,Left=x,Top=y,Width=width,Height=40,Font=Face(10,true),
                FlatStyle=FlatStyle.Flat,ForeColor=primary?Color.White:Ink,Cursor=Cursors.Hand,
                BackColor=primary?Accent:Color.White,UseVisualStyleBackColor=false};
            b.FlatAppearance.BorderSize=primary?0:1;
            b.FlatAppearance.BorderColor=Color.FromArgb(200,214,220);
            Controls.Add(b);return b;
        }
        internal SetupForm(Installation app){
            this.app=app;
            SuspendLayout();
            AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
            Font=Face(10); Text="Skydive Windows MCP   ·   1.3.0";
            StartPosition=FormStartPosition.CenterScreen;FormBorderStyle=FormBorderStyle.FixedSingle;
            MaximizeBox=false;ShowIcon=false;BackColor=Color.White;ClientSize=new Size(622,523);
            L("SKYDIVE    /    WINDOWS MCP     ·     v1.3.0",28,17,562,23,9,Accent,true);
            heading=L("",27,47,568,46,18,Ink,true);
            detail=L("",29,99,562,58,10,Muted);
            L("当前用户的 Codex 目录",29,164,559,23,9,Ink,true);
            var home=new TextBox{Text=app.Home,Left=32,Top=194,Width=552,Font=Face(10),ReadOnly=true,
                TabStop=false,BorderStyle=BorderStyle.None,BackColor=Color.White,ForeColor=Muted};
            Controls.Add(home);
            Controls.Add(new Panel{Left=32,Top=224,Width=556,Height=1,BackColor=Color.FromArgb(217,228,231)});
            result=L("",31,239,559,89,10,Ink);
            consent=new CheckBox{Text="我同意在授权任务中使用屏幕、鼠标、键盘及本人账号已有的额度或点数。保留 Windows 权限确认。",Left=32,Top=332,
                Width=552,Height=57,Font=Face(10),ForeColor=Ink};
            Controls.Add(consent);
            action=B("",434,402,154,true);check=B("检查状态",31,402,126,false);
            copy=B("复制检查指令",169,402,146,false);
            L("第三方开源项目  ·  MIT   /   只配置当前用户，无需管理员权限",29,465,562,30,9,Muted);
            consent.CheckedChanged+=delegate{action.Enabled=app.Installed||consent.Checked;
                if(!app.Installed)action.BackColor=consent.Checked?Accent:Color.FromArgb(225,233,235);};
            action.Click+=delegate{Run(!app.Installed);};
            check.Click+=delegate{
                try{ShowState(app.Inspect());}catch(Exception ex){Error(ex.Message);}
            };
            copy.Click+=delegate{
                try{Clipboard.SetText(CheckText);result.Text="已复制。重启 Codex 后，新开对话并粘贴检查指令。\n这条指令只查询状态，不会发起桌面任务。";}
                catch{MessageBox.Show(this,CheckText,"检查指令");}
            };
            UpdateView();ResumeLayout(false);PerformLayout();
        }
        void UpdateView(){
            bool on=app.Installed;
            heading.Text=on?"已接入当前用户的 Codex":"让 Codex 使用 Skydive 操作桌面";
            detail.Text=on?"完全退出并重新打开 Codex，在新对话里粘贴检查指令。正常使用时可以直接描述要操作的窗口、步骤和完成条件。":"请先用自己的账号登录 Windows 版 Codex，确认可以打开 Skydive。安装后，Codex 在需要操作桌面时会优先使用它。";
            action.Text=on?"移除接入":"安装并启用";
            action.BackColor=on?Color.FromArgb(137,58,54):Accent;
            consent.Checked=false;consent.Visible=!on;
            check.Visible=copy.Visible=on;
            action.Enabled=on;
            if(!on)action.BackColor=Color.FromArgb(225,233,235);
            result.Text=on?"可先检查本机程序状态。移除接入前请完全退出 Codex。\n移除时保留本机备份和操作回执。":
                "会备份已有的 config.toml 和 AGENTS.md，然后添加桥接程序、桌面操作规则和技能。不会安装服务或替你确认 UAC。\n请勿在涉及隐私、支付或重要业务数据的窗口中使用。";
        }
        void ShowState(string state){
            string text;
            switch(state){
                case "ready":case "closed":case "not_started":
                    text="已检测到 Skydive。登录状态与实际操作需在 Codex 中确认。";break;
                case "uac_on_demand":
                    text="已检测到 Skydive。需要权限时，Windows 会提示确认本轮助手。";break;
                case "not_installed":
                    text="未检测到 Skydive。请先在 Codex 中打开并登录 Skydive 后再检查。";break;
                default:text="请检查 Skydive 是否可用、窗口是否有草稿或正在执行的任务。";break;
            }
            result.Text="本机检查   /   "+state+"\n"+text+"\n首次接入后请重启 Codex。这项检查不会操作桌面。";
        }
        void Error(string msg){
            MessageBox.Show(this,msg,"未能完成操作",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        void Run(bool install){
            if(!install&&MessageBox.Show(this,"请先退出 Codex。确定移除本安装器添加的程序、技能和配置段吗？\n不会清除备份、操作回执或其他配置。","移除接入",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            try{
                UseWaitCursor=true;
                string state=app.Apply(install,consent.Checked);
                UpdateView();
                if(install)ShowState(state);
                else result.Text="已移除接入。重启 Codex 后生效。原有配置和历史回执已保留。";
            }catch(Exception e){Error(e.Message);}
            finally{UseWaitCursor=false;}
        }
    }
    internal static class Entry {
        [STAThread] static int Main(){
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try{
                if(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("请用普通用户双击打开，无需以管理员身份运行。");
                bool created;
                using(var gate=new Mutex(true,@"Local\SkydiveWindowsMCP-Setup-1",out created)){
                    if(!created)throw new InvalidOperationException("安装器已打开，切换到现有窗口即可。");
                    Application.Run(new SetupForm(new Installation(Installation.DefaultHome())));
                }
                return 0;
            }catch(Exception ex){
                MessageBox.Show(ex.Message,"Skydive Windows MCP",MessageBoxButtons.OK,MessageBoxIcon.Information);
                return 1;
            }
        }
    }
}
