using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class DesignerCommandsTests
{
    private static PageDocument Example()
    {
        var project = PageDocument.CreateEmpty();
        project.Code = """
            public partial class Page1 : PageBase
            {
                // Developer business logic, including API/service/database calls, is opaque to deletion.
                public string Customer { get; set; } = "Ada";
                public List<string> Products { get; } = new() { "Drill" };
                void SaveItem() { Customer = "Saved"; }
                async Task SaveAsync() { await Task.Yield(); SaveItem(); }
                void WithParameter(string value) { }
                static void StaticHandler() { }
                async void UnsafeHandler() { await Task.Yield(); }
                Task<int> ResultHandler() => Task.FromResult(1);
                class Nested { void SaveItem() { } }
            }
            """;
        var panel = Add(ControlKind.Panel, "Panel1");
        var button = Add(ControlKind.Button, "SaveButton");
        button.ParentId = panel.Id;
        button.OnClick = "SaveItem";
        Add(ControlKind.Button, "OtherButton").OnClick = "SaveItem";
        var input = Add(ControlKind.TextBox, "NameInput");
        input.ParentId = panel.Id;
        input.Binding = new() { Source = "Customer", Mode = BindingMode.TwoWay };
        Add(ControlKind.Label, "NameLabel").Binding.Source = "Customer";
        Add(ControlKind.Grid, "Grid1").Binding.CollectionSource = "Products";
        return project;

        FsControl Add(ControlKind kind, string name)
        {
            var control = PageDocument.NewControl(kind, name, 24, 32);
            project.Controls.Add(control);
            return control;
        }
    }

    private static FsControl Named(PageDocument p, string name) => p.Controls.Single(c => c.Name == name);
    private static void AssertCompiles(PageDocument p)
    {
        var result = PageCompiler.Compile(p);
        Assert.IsNotNull(result.PageType, string.Join("\n", result.Errors.Select(e => e.Message)));
    }

    [TestMethod]
    public void DeleteSharedHandlerRemovesOnlyControlMarkupAndPreservesCodeBehind()
    {
        var project = Example();
        var commands = new DesignerCommands(project);
        var codeBehind = CodeGenerator.CodeBehind(project);
        var button = Named(project, "SaveButton");
        commands.Delete(commands.PreviewDelete(button.Id));
        Assert.DoesNotContain("SaveButton", CodeGenerator.Razor(project));
        Assert.DoesNotContain("SaveButton", CodeGenerator.Designer(project, true));
        Assert.AreEqual("SaveItem", Named(project, "OtherButton").OnClick);
        Assert.AreEqual(codeBehind, CodeGenerator.CodeBehind(project));
        AssertCompiles(project);
    }

    [TestMethod]
    public void DeleteBoundTextboxAndGridPreservesSharedModelsAndOtherBinding()
    {
        var project = Example();
        var commands = new DesignerCommands(project);
        var code = project.Code;
        foreach (var name in new[] { "NameInput", "Grid1" }) commands.Delete(commands.PreviewDelete(Named(project, name).Id));
        Assert.AreEqual("Customer", Named(project, "NameLabel").Binding.Source);
        Assert.DoesNotContain("Grid1", CodeGenerator.Designer(project, false));
        Assert.AreEqual(code, project.Code);
        AssertCompiles(project);
    }

    [TestMethod]
    public void NestedDeleteUndoRedoRestoresIdsBindingsOrderAndLaterUserEdits()
    {
        var project = Example();
        var commands = new DesignerCommands(project);
        var nested = PageDocument.NewControl(ControlKind.Panel, "NestedPanel", 0, 0);
        nested.ParentId = Named(project, "Panel1").Id;
        project.Controls.Add(nested);
        var leaf = PageDocument.NewControl(ControlKind.Button, "LeafButton", 1, 2);
        leaf.ParentId = nested.Id;
        leaf.OnClick = "SaveAsync";
        project.Controls.Add(leaf);
        var before = project.Controls.Select(c => c.Id).ToList();
        var registry = ControlRegistry.Inspect(project);
        var plan = commands.PreviewDelete(Named(project, "Panel1").Id);
        Assert.HasCount(5, plan.ControlIds);
        commands.Delete(plan);
        project.Code += "\n// Later manual edit\n";
        project.Css += "\n/* Later CSS */";
        var laterCode = project.Code;
        var laterCss = project.Css;
        commands.Undo();
        CollectionAssert.AreEqual(before, project.Controls.Select(c => c.Id).ToList());
        Assert.AreEqual(nested.Id, Named(project, "LeafButton").ParentId);
        Assert.AreEqual(BindingMode.TwoWay, Named(project, "NameInput").Binding.Mode);
        Assert.AreEqual("SaveAsync", Named(project, "LeafButton").OnClick);
        Assert.AreEqual(registry.Single(r => r.Name == "LeafButton").StructuralPath,
            ControlRegistry.Inspect(project).Single(r => r.Name == "LeafButton").StructuralPath);
        commands.Redo();
        Assert.AreEqual(laterCode, project.Code);
        Assert.AreEqual(laterCss, project.Css);
        Assert.IsFalse(commands.CanRedo);
        AssertCompiles(project);
    }

    [TestMethod]
    public void RenamePreservesIdAndCSharpAndUndoKeepsLaterPropertyChanges()
    {
        var project = Example();
        var commands = new DesignerCommands(project);
        var control = Named(project, "SaveButton");
        var originalId = control.Id;
        var originalCode = project.Code;
        commands.Rename(originalId, "SubmitButton");
        control.Text = "Manual caption";
        commands.Undo();
        Assert.AreEqual("SaveButton", control.Name);
        Assert.AreEqual("Manual caption", control.Text);
        commands.Redo();
        Assert.AreEqual("SubmitButton", control.Name);
        Assert.AreEqual(originalId, control.Id);
        Assert.AreEqual(originalCode, project.Code);
        Assert.AreEqual("SaveItem", control.OnClick);
        AssertCompiles(project);
    }

    [TestMethod]
    public void DuplicateNamesCyclesAndMissingParentsAreRejectedWithoutMutation()
    {
        var project = Example();
        var commands = new DesignerCommands(project);
        var before = project.ToJson();
        var button = Named(project, "SaveButton");
        Assert.Throws<InvalidOperationException>(() => commands.Rename(button.Id, "OtherButton"));
        Assert.Throws<InvalidOperationException>(() => commands.Rename(button.Id, "SaveItem"));
        Assert.Throws<InvalidOperationException>(() => commands.Rename(button.Id, "bad name"));
        var panel = Named(project, "Panel1");
        Assert.Throws<InvalidDataException>(() => commands.SetParent(panel.Id, panel.Id));
        Assert.Throws<InvalidDataException>(() => commands.SetParent(button.Id, "missing"));
        Assert.AreEqual(before, project.ToJson());
        Assert.IsFalse(commands.CanUndo);
    }

    [TestMethod]
    public void StaleContainerPreviewAndConflictingUndoAreAtomic()
    {
        var project = Example();
        var commands = new DesignerCommands(project);
        var plan = commands.PreviewDelete(Named(project, "Panel1").Id);
        var child = PageDocument.NewControl(ControlKind.Button, "AddedChild", 0, 0);
        child.ParentId = plan.RootId;
        project.Controls.Add(child);
        var before = project.ToJson();
        Assert.Throws<InvalidOperationException>(() => commands.Delete(plan));
        Assert.AreEqual(before, project.ToJson());
        commands.Delete(commands.PreviewDelete(plan.RootId));
        var replacement = PageDocument.NewControl(ControlKind.Button, "SaveButton", 0, 0);
        project.Controls.Add(replacement);
        before = project.ToJson();
        Assert.Throws<InvalidDataException>(() => commands.Undo());
        Assert.AreEqual(before, project.ToJson());
        Assert.IsTrue(commands.CanUndo);
    }

    [TestMethod]
    public void RedoDoesNotRemoveSubsequentVisualEdits()
    {
        var project = Example();
        var commands = new DesignerCommands(project);
        var id = Named(project, "SaveButton").Id;
        commands.Delete(commands.PreviewDelete(id));
        commands.Undo();
        Named(project, "SaveButton").Text = "Edited after undo";
        Assert.Throws<InvalidOperationException>(() => commands.Redo());
        Assert.AreEqual("Edited after undo", Named(project, "SaveButton").Text);
    }

    [TestMethod]
    public void SaveAndReopenPreservesDocumentHierarchyAndDeletion()
    {
        var project = Example();
        var commands = new DesignerCommands(project);
        commands.Delete(commands.PreviewDelete(Named(project, "SaveButton").Id));
        var reopened = PageDocument.FromJson(project.ToJson());
        Assert.AreEqual(project.DocumentId, reopened.DocumentId);
        Assert.IsFalse(reopened.Controls.Any(c => c.Name == "SaveButton"));
        Assert.AreEqual(Named(project, "NameInput").ParentId, Named(reopened, "NameInput").ParentId);
        Assert.AreEqual(project.Code, reopened.Code);
        commands.Undo();
        reopened = PageDocument.FromJson(project.ToJson());
        Assert.AreEqual("SaveItem", Named(reopened, "SaveButton").OnClick);
        AssertCompiles(reopened);
    }

    [TestMethod]
    public void InvalidMappingAndDuplicateIdsAreRejected()
    {
        var project = Example();
        Assert.Throws<InvalidOperationException>(() => new DesignerCommands(project).PreviewDelete("unknown"));
        project.Controls[1].Id = project.Controls[0].Id;
        Assert.Throws<InvalidDataException>(() => PageDocument.FromJson(project.ToJson()));
    }

    [TestMethod]
    public void ExistingCompatibleHandlersAreReusableWithoutDuplicateStubs()
    {
        var project = Example();
        var handlers = HandlerCatalog.Inspect(project);
        Assert.IsTrue(handlers.Any(h => h.Name == "SaveItem"));
        Assert.IsTrue(handlers.Any(h => h.Name == "SaveAsync"));
        foreach (var name in new[] { "WithParameter", "StaticHandler", "UnsafeHandler", "ResultHandler" })
        {
            Assert.IsFalse(handlers.Any(h => h.Name == name));
            Assert.Throws<InvalidOperationException>(() => HandlerCatalog.Ensure(project, name));
        }
        var code = project.Code;
        new DesignerCommands(project).Delete(new DesignerCommands(project).PreviewDelete(Named(project, "SaveButton").Id));
        var replacement = PageDocument.NewControl(ControlKind.Button, "SubmitButton", 0, 0);
        replacement.OnClick = "SaveAsync";
        project.Controls.Add(replacement);
        Assert.AreEqual(code, HandlerCatalog.Ensure(project, "SaveAsync"));
        AssertCompiles(project);
    }

    [TestMethod]
    public void StubInsertionUsesFormClassRatherThanLastBrace()
    {
        var project = Example();
        project.Code += "\nclass Unrelated { }\n";
        project.Code = HandlerCatalog.Ensure(project, "NewHandler");
        Assert.IsTrue(HandlerCatalog.Inspect(project).Any(h => h.Name == "NewHandler"));
        var once = project.Code;
        Assert.AreEqual(once, HandlerCatalog.Ensure(project, "NewHandler"));
        AssertCompiles(project);
    }

    [TestMethod]
    public void ExplicitReferencePreviewOnlyChangesTheControlSymbol()
    {
        var project = Example();
        project.Code = project.Code.Replace("void SaveItem() { Customer = \"Saved\"; }", """
            void SaveItem()
            {
                SaveButton.Text = "Saved";
                var literal = "SaveButton"; // SaveButton stays here
                { var SaveButton = "local"; Customer = SaveButton; }
            }
            """);
        var preview = ControlRefactoring.Preview(project, "SaveButton", "SubmitButton");
        Assert.AreEqual(1, preview.ReferenceCount);
        StringAssert.Contains(preview.UpdatedCode, "SubmitButton.Text");
        StringAssert.Contains(preview.UpdatedCode, "\"SaveButton\"; // SaveButton stays here");
        StringAssert.Contains(preview.UpdatedCode, "Customer = SaveButton;");
        Assert.AreEqual(preview.OriginalCode, project.Code);
        new DesignerCommands(project).Rename(Named(project, "SaveButton").Id, "SubmitButton");
        Assert.IsNotEmpty(PageCompiler.Compile(project).Errors);
        project.Code = preview.UpdatedCode;
        AssertCompiles(project);
    }
}
