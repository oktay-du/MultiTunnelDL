namespace MultiTunnelDL.Core;

public sealed record ReaderLayoutStyle(double FontSize=18,bool Bold=false,bool Italic=false,bool Underline=false,
    string Align="left",string? Color=null,string? Background=null,string? FontFamily=null,bool RightToLeft=false,
    bool Preformatted=false,double MarginTop=0,double MarginBottom=0,double Indent=0,
    double? Left=null,double? Top=null,double? Width=null,double? Height=null,bool Positioned=false,
    ReaderAffine? Transform=null,ReaderVectorPaint? VectorPaint=null,ReaderVectorClip[]? Clips=null);
public sealed record ReaderTextRun(string Text,ReaderLayoutStyle Style);
public sealed record ReaderLayoutResource(string Id,string Kind,string Format,long Bytes,string Label);
public sealed record ReaderLayoutBlock(string Kind,ReaderLayoutStyle Style,ReaderTextRun[] Runs,
    ReaderLayoutResource? Resource=null,string? Alternate=null,ReaderVectorShape? Shape=null);
public sealed record ReaderVectorPaint(string Fill="black",string Stroke="none",double StrokeWidth=1,double Opacity=1,
    double FillOpacity=1,double StrokeOpacity=1,string Rule="nonzero",string Cap="butt",string Join="miter");
public sealed record ReaderGradientStop(double Offset,uint Color);
public sealed record ReaderVectorGradient(string Kind,bool UserSpace,double[] Coordinates,ReaderGradientStop[] Stops,
    string Spread="pad",ReaderAffine? Transform=null);
public sealed record ReaderVectorShape(string Kind,double[] Coordinates,string? Fill=null,string? Stroke=null,
    double StrokeWidth=1,string? Path=null,ReaderVectorPaint? Paint=null,
    ReaderVectorGradient? FillGradient=null,ReaderVectorGradient? StrokeGradient=null);
public sealed record ReaderClipShape(string Kind,double[] Coordinates,string? Path,string Rule,ReaderAffine Transform);
public sealed record ReaderVectorClip(bool ObjectBounds,ReaderAffine Transform,ReaderClipShape[] Shapes);
public sealed record ReaderLayoutFont(string Family,bool Bold,bool Italic,ReaderLayoutResource Resource);
public sealed record ReaderLayoutPage(bool Fixed,double Width,double Height,ReaderLayoutBlock[] Blocks,ReaderLayoutFont[]? Fonts=null)
{
    public string PlainText=>string.Join(Environment.NewLine,Blocks.Select(block=>block.Kind=="text"?
        string.Concat(block.Runs.Select(run=>run.Text)):block.Alternate??block.Resource?.Label??"")
        .Where(value=>value.Length>0));
}
public sealed record LibraryReaderLayout(string Id,int Index,string Title,ReaderLayoutPage? Layout,int TotalBlocks=0,int? NextOffset=null);
