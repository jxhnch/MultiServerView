using MultiServerView.Core;
using Xunit;

namespace MultiServerView.Core.Tests;

public class WorkspaceOrderTests
{
    private static VaultStore NewVault(out string dir)
    {
        dir = Path.Combine(Path.GetTempPath(), "msv-ws-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var vault = new VaultStore(Path.Combine(dir, "vault.msv"));
        vault.Create("workspace-order-test-1");
        foreach (var (name, workspace, group) in new[]
        {
            ("a1", "Alpha", ""), ("a2", "Alpha", "web"), ("b1", "Beta", ""), ("b2", "Beta", "db"), ("g1", "Gamma", ""), ("loose", "", ""), ("only-group", "", "tools"),
        })
            vault.Upsert(new ServerEntry { Name = name, Host = name, Workspace = workspace, Group = group, Protocol = Protocol.Ssh });
        return vault;
    }

    private static string Key(string workspace, string group) => HostOrder.SectionKey(workspace, group);

    [Fact]
    public void The_order_is_saved_and_the_sections_of_each_workspace_stay_together_in_that_order()
    {
        var vault = NewVault(out var dir);
        try
        {
            vault.SetWorkspaceOrder(["Gamma", "Alpha", "Beta"]);

            Assert.Equal(["Gamma", "Alpha", "Beta"], vault.ListWorkspaceOrder());
            var groups = vault.ListGroupOrder().ToList();
            Assert.DoesNotContain(Key("", ""), groups);
            Assert.True(groups.IndexOf(Key("", "tools")) < groups.IndexOf(Key("Gamma", "")));
            Assert.True(groups.IndexOf(Key("Gamma", "")) < groups.IndexOf(Key("Alpha", "")));
            Assert.True(Math.Max(groups.IndexOf(Key("Alpha", "")), groups.IndexOf(Key("Alpha", "web"))) < Math.Min(groups.IndexOf(Key("Beta", "")), groups.IndexOf(Key("Beta", "db"))));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Groups_keep_their_own_order_inside_a_workspace()
    {
        var vault = NewVault(out var dir);
        try
        {
            vault.SetGroupOrder([Key("Beta", "db"), Key("Beta", ""), Key("Alpha", "web"), Key("Alpha", "")]);
            vault.SetWorkspaceOrder(["Beta", "Alpha"]);

            var groups = vault.ListGroupOrder().ToList();
            Assert.True(groups.IndexOf(Key("Beta", "db")) < groups.IndexOf(Key("Beta", "")));
            Assert.True(groups.IndexOf(Key("Alpha", "web")) < groups.IndexOf(Key("Alpha", "")));
            Assert.True(groups.IndexOf(Key("Beta", "")) < groups.IndexOf(Key("Alpha", "web")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void The_command_line_list_follows_the_workspace_order()
    {
        var vault = NewVault(out var dir);
        try
        {
            vault.SetWorkspaceOrder(["Gamma", "Beta", "Alpha"]);
            var names = HostOrder.Sort(vault.List(), vault.ListGroupOrder(), vault.ListWorkspaceOrder()).Select(s => s.Name).ToList();

            Assert.True(names.IndexOf("g1") < names.IndexOf("b1"));
            Assert.True(names.IndexOf("b2") < names.IndexOf("a1"));
            Assert.Equal("loose", names[^1]);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_workspace_without_a_saved_place_comes_after_the_ones_with_one_and_names_are_trimmed()
    {
        var hosts = new[]
        {
            new ServerEntry { Name = "x", Workspace = "Zed" },
            new ServerEntry { Name = "y", Workspace = "Alpha" },
            new ServerEntry { Name = "z", Workspace = "Beta" },
        };
        var names = HostOrder.Sort(hosts, null, ["Zed"]).Select(s => s.Name).ToList();
        Assert.Equal(["x", "y", "z"], names);

        var vault = NewVault(out var dir);
        try
        {
            vault.SetWorkspaceOrder([" Beta ", "", "Beta", "Alpha"]);
            Assert.Equal(["Beta", "Alpha"], vault.ListWorkspaceOrder());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
