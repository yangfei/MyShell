using MyShell.App.Shell;
using MyShell.Core.Config;
using MyShell.Core.Security;
using MyShell.Core.Sessions;

namespace MyShell.App.Tests;

/// <summary>工作区的主密码流程：设置、更改、移除时把会话库里的密文重新加密并同步打开着的标签条目。</summary>
public sealed class MasterPasswordWorkspaceTests
{
    [Fact]
    public void 设置_更改_移除主密码_会话密文跟着换且标签条目同步()
    {
        string root = Path.Combine(Path.GetTempPath(), "myshell-master-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(Path.Combine(root, "Documents"), Path.Combine(root, "Local"));
            var workspace = new WorkspaceStore(paths);
            var entry = new SessionEntry { Name = "测试会话", Host = "127.0.0.1", Port = 22, UserName = "u" };
            entry.Password = workspace.Protector.Protect("pw");
            workspace.Sessions.Save(entry);
            workspace.ReloadCatalog();
            var tab = workspace.OpenSession(entry);
            try
            {
                Assert.False(workspace.Protector.HasMasterPassword);
                int set = workspace.SetMasterPassword("master-1", 1000);
                Assert.Equal(1, set);
                Assert.True(workspace.Protector.HasMasterPassword);
                Assert.True(workspace.Protector.IsUnlocked);
                Assert.True(File.Exists(paths.MasterPassword));
                Assert.DoesNotContain("master-1", File.ReadAllText(paths.MasterPassword), StringComparison.Ordinal);
                SessionEntry afterSet = workspace.Sessions.Load().Sessions.Single();
                Assert.Equal(MasterPasswordProtector.SchemeName, afterSet.Password.Scheme);
                Assert.StartsWith(MasterPasswordProtector.CiphertextPrefix, afterSet.Password.Data, StringComparison.Ordinal);
                Assert.Equal("pw", workspace.Protector.Unprotect(afterSet.Password));
                Assert.Equal(MasterPasswordProtector.SchemeName, tab.Entry.Password.Scheme);

                var fresh = new MasterPasswordProtector(paths.MasterPassword);
                Assert.True(fresh.IsLocked);
                Assert.Null(fresh.Unprotect(afterSet.Password));
                Assert.False(fresh.Unlock("wrong"));
                Assert.True(fresh.Unlock("master-1"));
                Assert.Equal("pw", fresh.Unprotect(afterSet.Password));

                Assert.Throws<InvalidOperationException>(() => workspace.ChangeMasterPassword("wrong", "master-2"));
                int changed = workspace.ChangeMasterPassword("master-1", "master-2");
                Assert.Equal(1, changed);
                var afterChange = new MasterPasswordProtector(paths.MasterPassword);
                Assert.False(afterChange.Unlock("master-1"));
                Assert.True(afterChange.Unlock("master-2"));
                SessionEntry changedEntry = workspace.Sessions.Load().Sessions.Single();
                Assert.Equal("pw", afterChange.Unprotect(changedEntry.Password));
                Assert.Equal("pw", workspace.Protector.Unprotect(tab.Entry.Password));

                Assert.Throws<InvalidOperationException>(() => workspace.RemoveMasterPassword("wrong"));
                int removed = workspace.RemoveMasterPassword("master-2");
                Assert.Equal(1, removed);
                Assert.False(workspace.Protector.HasMasterPassword);
                Assert.False(File.Exists(paths.MasterPassword));
                SessionEntry final = workspace.Sessions.Load().Sessions.Single();
                Assert.Equal(DpapiSecretProtector.SchemeName, final.Password.Scheme);
                Assert.Equal("pw", new DpapiSecretProtector().Unprotect(final.Password));
                Assert.Equal(DpapiSecretProtector.SchemeName, tab.Entry.Password.Scheme);
            }
            finally
            {
                tab.Connection?.Dispose();
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}