using System.Diagnostics;
using System.Runtime.Versioning;
using BlazorStudio.Forms.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace BlazorStudio.Forms.Tests;

[TestClass]
public sealed class SqlServerStoreTests
{
    [TestMethod]
    public void SqlModelIncludesTenantKeysConcurrencyTokensAndTenantForeignKeys()
    {
        using var db=new FormsDbContext(new DbContextOptionsBuilder<FormsDbContext>().UseSqlServer("Server=localhost;Database=NotOpened;Integrated Security=true;TrustServerCertificate=true").Options);
        var sql=db.Database.GenerateCreateScript(); StringAssert.Contains(sql,"StudioForms"); StringAssert.Contains(sql,"Latin1_General_100_BIN2"); StringAssert.Contains(sql,"FOREIGN KEY ([TenantId], [FormId])");
        Assert.IsTrue(db.Model.FindEntityType(typeof(StoredFormRow))!.FindProperty(nameof(StoredFormRow.Token))!.IsConcurrencyToken);
        Assert.HasCount(2,db.Model.FindEntityType(typeof(StoredFormRow))!.FindPrimaryKey()!.Properties);
    }
    [TestMethod]
    [SupportedOSPlatform("windows")]
    public async Task SqlServerRoundTripTenantIsolationConcurrencyAndResponseTransactions()
    {
        const string executable=@"C:\Program Files\Microsoft SQL Server\150\Tools\Binn\SqlLocalDB.exe";
        if(!OperatingSystem.IsWindows()||!File.Exists(executable)) Assert.Inconclusive("SQL Server LocalDB is unavailable.");
        var instance="BlazorStudioForms_"+Guid.NewGuid().ToString("N"); bool created=false;
        var connection=$"Server=(localdb)\\{instance};Database=FormsTest;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=20;";
        var options=new DbContextOptionsBuilder<FormsDbContext>().UseSqlServer(connection).Options;
        try
        {
            await Run(executable,"create",instance,"15.0","-s"); created=true;
            await using(var db=new FormsDbContext(options)) await db.Database.EnsureCreatedAsync();
            var store=new SqlServerFormStore(new Factory(options)); using var fixture=new FormFixture();
            var service=new FormService(store,fixture.Actor,fixture.Policy,fixture.Schema,fixture.Actions,fixture.Sources,fixture.Limits,[],new(TimeProvider.System));
            var definition=FormFixture.Definition(); var draft=await service.SaveDraftAsync(definition,null); var published=await service.PublishAsync(definition.Id,draft.Token);
            Assert.IsNull(await store.GetAsync("TenantB",definition.Id)); Assert.IsNull(await store.GetAsync("tenanta",definition.Id));
            var first=FormFixture.Definition(); first.Id=definition.Id; first.Name="Winner";
            await service.SaveDraftAsync(first,published.Token);
            await Assert.ThrowsExactlyAsync<FormConflictException>(()=>service.SaveDraftAsync(first,published.Token));
            var response=await service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),Guid.NewGuid());
            Assert.IsNull(await store.GetResponseAsync("TenantB",response.Response!.Id));
            var again=await service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),response.Response.Id);
            Assert.AreEqual(response.Response.Token,again.Response!.Token);
            var latest=await service.LoadDraftAsync(definition.Id); await service.PublishAsync(definition.Id,latest.Token);
            var stale=response.Response with { Id=Guid.NewGuid(), Token=Guid.NewGuid().ToString("N") };
            await Assert.ThrowsExactlyAsync<FormConflictException>(()=>store.WriteResponseAsync(stale,null));
        }
        finally
        {
            if(created)
            {
                // This connection string names only the random, dedicated test instance created above.
                await using(var db=new FormsDbContext(options)) await db.Database.EnsureDeletedAsync();
                SqlConnection.ClearAllPools(); await Run(executable,"stop",instance,"-k"); await Run(executable,"delete",instance);
            }
        }
    }
    sealed class Factory(DbContextOptions<FormsDbContext> options):IDbContextFactory<FormsDbContext> { public FormsDbContext CreateDbContext()=>new(options); }
    static async Task Run(string executable,params string[] arguments)
    {
        var start=new ProcessStartInfo(executable) { RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true };
        foreach(var arg in arguments) start.ArgumentList.Add(arg);
        using var process=Process.Start(start)!; var output=process.StandardOutput.ReadToEndAsync(); var error=process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); Assert.AreEqual(0,process.ExitCode,await output+await error);
    }
}
