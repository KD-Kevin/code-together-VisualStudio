using System;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace CodeTogether.VisualStudio
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(CodeTogetherWindow))]
    [ProvideToolWindow(typeof(ScreenshotPreviewWindow), Transient = true)]
    [ProvideToolWindow(typeof(ScriptContextWindow), DocumentLikeTool = true, Transient = true)]
    [Guid("403B3499-7B6D-4AF9-AB67-53446B0F7433")]
    public sealed class CodeTogetherPackage : AsyncPackage
    {
        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            var commands = (OleMenuCommandService)await GetServiceAsync(typeof(IMenuCommandService));
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            var commandSet = new Guid("1221F512-9775-42E0-BFB8-80EEC20FEC19");
            commands.AddCommand(new MenuCommand(OpenWindow, new CommandID(commandSet, 0x100)));
            commands.AddCommand(new MenuCommand(OpenScreenshotPreview, new CommandID(commandSet, 0x101)));
            EditorCollaboration.Instance.OpenVersion = OpenScriptContext;
        }

        private async Task OpenScriptContext(RemoteDocument version)
        {
            var window = (ScriptContextWindow)await FindToolWindowAsync(typeof(ScriptContextWindow), 0, true, DisposalToken);
            await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
            if (!(window?.Frame is IVsWindowFrame frame)) throw new InvalidOperationException("Visual Studio could not open the script context.");
            window.Show(version);
            frame.SetProperty((int)__VSFPROPID.VSFPROPID_Caption, window.Caption);
            Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(frame.Show());
            window.FocusEditor();
        }

        private void OpenWindow(object sender, EventArgs args)
        {
            _ = JoinableTaskFactory.RunAsync(async () => await ShowToolWindowAsync(typeof(CodeTogetherWindow), 0, true, DisposalToken));
        }

        private void OpenScreenshotPreview(object sender, EventArgs args)
        {
            _ = JoinableTaskFactory.RunAsync(async () =>
            {
                await ShowToolWindowAsync(typeof(CodeTogetherWindow), 0, true, DisposalToken);
                await ShowToolWindowAsync(typeof(ScreenshotPreviewWindow), 0, true, DisposalToken);
            });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                EditorCollaboration.Instance.OpenVersion = null;
                EditorCollaboration.Instance.StopHeartbeat();
                SessionController.Instance.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    [Guid("6EBD787D-7C1F-40C5-8ADC-E2B942FF68FA")]
    public sealed class CodeTogetherWindow : ToolWindowPane
    {
        public CodeTogetherWindow()
        {
            Caption = "Code Together";
            Content = new SessionPanel();
        }
    }
}

