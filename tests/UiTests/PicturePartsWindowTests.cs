using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using LoadTestingTool.Execution;
using LoadTestingTool.Execution.Desktop;
using Xunit;

namespace UiTests;

public class PicturePartsWindowTests
{
    [AvaloniaFact]
    public void The_window_shows_the_parts_and_checks_and_saves_a_part_added_and_one_removed()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Path);
        var png = Path.Combine(dir.Path, "customer.png");
        var rgba = Enumerable.Repeat((byte)255, 200 * 100 * 4).ToArray();
        var picture = new PngImage(200, 100, rgba);
        File.WriteAllBytes(png, picture.Encode());
        ImageReferenceStore.Save(png, picture, new ImageReference
        {
            Masks = [new ImageBox(10, 10, 80, 20, "field"), new ImageBox(120, 60, 40, 12, "learned")],
            Checks = [new ImageValueCheck { Css = "#name", Kind = "column", Expect = "customer", Field = true }, new ImageValueCheck { Css = "#date", Kind = "shape", Expect = "2026-12-19" }, new ImageValueCheck { Css = "#notes", Kind = "any" }],
        });
        var window = new LoadTestingTool.UI.PicturePartsWindow(dir.Path);
        window.Show();
        T Find<T>(string tag) where T : Control => window.GetVisualDescendants().OfType<T>().First(c => Equals(c.Tag, tag));
        Assert.Equal("customer: 200×100, 2 part(s) left out", Find<TextBlock>("pictures-heading").Text);
        Assert.Equal(2, Find<Canvas>("pictures-canvas").Children.Count);
        var checks = Find<StackPanel>("pictures-checks").GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("#name is the row's column customer", checks);
        Assert.Contains("#date looks like \"2026-12-19\" (other digits are fine)", checks);

        window.AddPart(new Rect(new Point(150, 5), new Point(190, 30)));
        window.Select(new Point(130, 65));      // the learned part
        window.RemoveSelected();
        Find<Button>("pictures-check-remove").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));   // the #name check
        Find<Button>("pictures-save").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        var (_, saved) = ImageReferenceStore.Load(png);
        Assert.Equal(["field", "by hand"], saved.Masks.Select(m => m.Why));
        Assert.Equal(new ImageBox(150, 5, 40, 25, "by hand"), saved.Masks[1]);
        Assert.DoesNotContain(saved.Checks, c => c.Css == "#name");
        Assert.True(File.Exists(Path.Combine(dir.Path, "customer.preview.png")));

        Find<Button>("pictures-forget").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(File.Exists(png));
        Assert.Equal("No smart pictures yet.", Find<TextBlock>("pictures-heading").Text);
        window.Close();
    }
}
