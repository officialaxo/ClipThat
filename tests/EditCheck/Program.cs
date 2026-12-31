using System.Diagnostics;
using ClipThat.Core;
using ClipThat.Engine.Editing;

// Saves a clip with edits applied, so the result can be looked at with ClipCheck.
// Usage: EditCheck clip.mp4 output.mp4 plain|cuts|all [sound file]
const long S = EditPlan.Second;
using var surface = new PreviewSurface(new System.Windows.Forms.Form().Handle);
var clip = ClipDetails.Read(args[0]);
Console.WriteLine($"{clip.Width}x{clip.Height} {clip.Fps} FPS {clip.Length / (double)S:0.00}s, sounds: {string.Join(", ", clip.Sounds)}, mix {clip.HasMix}");
var plan = EditPlan.For(clip.Length);
if (args[2] == "cuts") plan = plan.Split(2 * S)!.Split(4 * S)!.RemovePiece(2) is { } p ? p : plan;
if (args[2] == "all")
{
    plan = plan.Split(S)!.Split(2 * S)!.Split(3 * S)!;
    var k = plan.Pieces;
    plan = plan with
    {
        Vertical = args.Contains("vertical"),
        Pieces = [k[0] with { Transition = TransitionKind.Black }, k[1] with { Transition = TransitionKind.Fade, Zoom = 2, X = 0.2 }, k[2] with { Transition = TransitionKind.Slide, Speed = 0.5 }, k[3] with { Transition = TransitionKind.White, Speed = 2 }],
        Ending = TransitionKind.Black,
        Items = [new EditItem { Id = 20, Kind = EditItemKind.Hide, Start = 0, End = clip.Length, X = 0.3, Y = 0.3, Width = 0.3, Height = 0.3 }, new EditItem { Id = 21, Kind = EditItemKind.Image, Start = S, End = 3 * S }],
    };
    if (args.Length > 3 && File.Exists(args[3])) plan = plan.With(new EditItem { Id = 22, Kind = EditItemKind.Sound, Path = args[3], Start = S, End = clip.Length });
}
if (args.Contains("quiet")) plan = plan with { Volumes = clip.Sounds.ToDictionary(s => s.Name, s => s.Name == "Game" ? 0.0 : 1.0) };
var pixels = new byte[100 * 100 * 4];
for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (0, 64, 128, 128); // see-through orange
var art = plan.Items.Where(i => i.Kind == EditItemKind.Image).Select(i => new EditArt(i, new Area(0.6, 0.6, 0.2, 0.2), 100, 100, pixels)).ToList();
var watch = Stopwatch.StartNew();
var failure = "";
var work = new Thread(() => { try { EditExport.Save(args[0], clip, plan, art, args[1], surface.AdapterId, new Progress<double>(), default); } catch (Exception e) { failure = e.ToString(); } });
work.Start();
work.Join();
var length = new EditTimeline(plan).Length / (double)S;
Console.WriteLine($"saved {length:0.00}s of video in {watch.Elapsed.TotalSeconds:0.0}s, {new FileInfo(args[1]) switch { { Exists: true } f => f.Length / 1048576.0, _ => 0 }:0.0} MB {failure}");
