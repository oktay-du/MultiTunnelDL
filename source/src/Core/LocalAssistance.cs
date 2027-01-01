namespace MultiTunnelDL.Core;

public sealed record AssistanceRequest(string? Query);
public sealed record AiFeature(string Id,string Name,string State,string Detail)
{
    // Public immutable examples only. They do not include the user's data or device state.
    public string Example=>Id switch{
        "action-suggest"=>"For an ongoing download, enter “How can I throttle the tempo?” and check the suggested bandwidth control.",
        "click-to-do"=>"Take the identifier of a delivery from a screenshot. Close other windows with private data. Often, \"recognize text\" for a single file is enough.",
        "copilot-key"=>"During a transmission with Ctrl+K, open the action search and find \"operating aids\".",
        "recall"=>"Hide the image with the delivery number before screen sharing, select ‘Hide window when shooting’ in the window; other windows remain visible.",
        "studio-effects"=>"For a video conference, soften the background of a camera. MultiTunnelDL does not make video calls. A static cover image with a solid color border can be freed locally.",
        "app-content-search"=>"Search for \"checksum\" in the accompanying text of a download and find the line with SHA-256 directly.",
        "phi-silica"=>"Shorten a long installation manual to prerequisites and important steps. The example shows original lines first. Select the model \"Phi Silica · RTX\" under \"Local AI\" and use \"Short Version Model\".",
        "imaging"=>"Free up the subject of a podcast cover against a solid color background. Save the result as a new PNG file.",
        "image-generation"=>"For an audiobook collection, create a cover with serial title and tape number. The local template draws text and forms without a generative model.",
        "ocr"=>"“Text area ...” reads selected lines with Windows OCR. Without a language packet, read the printed number via “Identification ...”. As a result, Ctrl+Shift+R opens the reading window.",
        "vsr"=>"Pause at a fuzzy point in the video and select \"Single Image\" in the player.",
        "onnx"=>"Bring a small preview of the download to double the edge length and compare the colored border with the original.",
        "onnx-genai"=>"In the example guide, first search for the storage space. Create a short version with \"Phi-3 · local\" and check the value in the original.",
        "windows-ml"=>"For a small image, select “Windows ML · CPU”, press “magnify 2x” and check the computing path mentioned in the status.",
        "directml"=>"Enlarge the same image with Windows ML and DirectX, and the status line shows the path used or the reason for the termination.",
        "local-cpu"=>"Enlarge a cover image without Windows AI. Select “CPU · internal” and save the preview separately from the original.",
        _=>""
    };
    public string Demo=>Id switch{
        "action-suggest" or "copilot-key"=>"actions",
        "app-content-search"=>"find",
        "phi-silica"=>"summary",
        "onnx-genai"=>"ask",
        "image-generation"=>"cover",
        "imaging" or "studio-effects"=>"cutout",
        "ocr"=>"ocr",
        "recall"=>"shield",
        "click-to-do"=>"sample",
        "directml"=>"directx",
        "windows-ml"=>"winml",
        "local-cpu" or "onnx"=>"cpu",
        "vsr"=>"motion",
        _=>""
    };
    public override string ToString()=>Name+" · "+State;
}
public sealed record Suggestions(DesktopAction[] Actions,bool Executes=false,string Method="local-text-similarity");

public static class LocalAssistance
{
    // Describes support in this build, not device readiness. Listing features never triggers a model acquisition.
    public static AiFeature[] Features()=>[
        new("action-suggest","Finding action","Local","Ctrl+K, Describe task and select suggestions. Word parts and examples determine the order. Opening leads to the selected view."),
        new("click-to-do","Click to Do","Optional","Windows analyzes the visible screen after confirmation. Requires a suitable device and unlocked Windows feature."),
        new("copilot-key","Copilot-Taste","Windows","Ctrl+K opens the action search. The copilot button retains its Windows function."),
        new("recall","Recall","Window protection","The screen can be hidden for supported Windows recording techniques, which can also affect screen sharing and visual aids, but not complete copy protection."),
        new("studio-effects","Kamerahintergrund","Windows","With supported hardware, you can find Studio effects in Windows Quick Settings, where you can edit the background of a single image."),
        new("app-content-search","Search for content","Local","Search for terms in the text or compare the colors of up to 32 selected images."),
        new("phi-silica","Windows-KI","Sprachmodell","The Windows AI button checks the system model. For Phi Silica on RTX, Aion via WebGPU or Phi-3 via Ollama under Local AI, check the models and select one. Use the \"Ask Model\" or \"Short Model\" text window."),
        new("imaging","Editing images","Local","Describe image uses Qwen3-VL locally via Ollama. Windows OCR, freestands and magnifiers are available separately."),
        new("image-generation","Image Generation","Local submission","The title image templates create PNGs from text and shapes. Generative Windows images from free text require a suitable device, package and model."),
        new("ocr","Recognising text","Optional","“Identification ...” compares character forms locally. For flow text, Windows requires an installed OCR language."),
        new("vsr","Enlarge video images","Local","With Windows VSR · 2x in preview, increase up to eight video images with the Windows VideoScaler."),
        new("onnx","ONNX Runtime","Indirect","The app checks the signature of your own 2x image model before computing. Windows ML uses the same filter as the internal CPU."),
        new("onnx-genai","ONNX Runtime GenAI","Package required","The optional package includes Phi-3 Mini 4K and ONNX Runtime GenAI for the CPU. MultiTunnelDL checks your package signature and all 23 files before each recap. No automatic installation."),
        new("windows-ml","Windows ML","Optional","Select CPU or DirectX for image magnification, and the comparison shows duration and image differences."),
        new("directml","DirectX","Windows ML","When image magnification is used, the status line shows whether a hardware adapter was used."),
        new("local-cpu","Image magnification","Local","CPU processes images and frames internally without Windows AI unlocking, and saves a new PNG file.")
    ];
}

public sealed partial class Engine
{
    // Only examples attached to commands. No paths, account fields, download names or past queries.
    private static string Examples(string id)=>id switch{
        "bandwidth"=>"Reduce speed throttle transfer bandwidth data rate",
        "accessibility"=>"Write enlarge to see larger readable use Gamepad Controller screen reader high contrast",
        "library"=>"Playback Listen to Playback Song Playlist Read Texts",
        "vision"=>"Upscale up sharp image text read screenshot increase text recognition images image size",
        "queue"=>"Continue stopping conflict downloads",
        "new"=>"Insert address Download start downloading link collector unselect hidden lines restore",
        "settings"=>"Users switch login unlock recovery forget one-time code",
        "chat"=>"Message write only locally stored broadcast destinations stopped display",
        "import"=>"Tag torrent file selection filter files",
        "search"=>"Finding search file sources",
        "help"=>"Shortcut Combinations Keyboard Combinations",
        "notices"=>"Failed messages Error log messages",
        "tunnels"=>"Switching encrypted connection data protection",
        "archive"=>"extract unpacking unpacking",
        _=>""
    };
    private static IEnumerable<string> Words(string text)=>text.Split([' ','\t','\r','\n',',','-','.','?','!',':','/'],
        StringSplitOptions.RemoveEmptyEntries).Select(NormalizeAction).Where(w=>w.Length>=2).Distinct();
    private static HashSet<string> Parts(string word)
    {
        var result=new HashSet<string>(StringComparer.Ordinal);
        string padded="^"+word+"$";
        for(int i=0;i<=padded.Length-3;i++)result.Add(padded.Substring(i,3));
        return result;
    }
    private static readonly Lazy<(DesktopAction Action,(string Word,HashSet<string> Parts)[] Terms)[]> DictionaryIndex=new(()=>
        ActionsForDesktop.Select(a=>(a,Words($"{a.Id} {a.Label} {a.Section} {a.Keywords} {Examples(a.Id)}")
            .Select(w=>(w,Parts(w))).ToArray())).ToArray());

    public static Suggestions Suggest(string? query)
    {
        AiPreferences.RequireLocal();
        if(string.IsNullOrWhiteSpace(query)||query.Length>160)
            throw new FormatException(I18n.Diagnostic("Describe a task with 1 to 160 characters.", "9bd593d8b43d"));
        var tokens=Words(query).Select(w=>(Word:w,Parts:Parts(w))).ToArray();
        double Score((string Word,HashSet<string> Parts) term,(string Word,HashSet<string> Parts) q)
        {
            if(term.Word==q.Word)return 1;
            if(q.Word.Length<4 || term.Word.Length<4)return 0;
            if(term.Word.StartsWith(q.Word,StringComparison.Ordinal))return 0.82;
            var value=term.Parts.Count(q.Parts.Contains)/Math.Sqrt(term.Parts.Count*q.Parts.Count);
            return value>=.54?value:0;
        }
        var hits=DictionaryIndex.Value.Select(row=>(row.Action,Weight:tokens.Sum(q=>row.Terms.Max(t=>Score(t,q)))))
            .Where(x=>x.Weight>0).OrderByDescending(x=>x.Weight).ThenBy(x=>x.Action.Id,StringComparer.Ordinal)
            .Take(5).Select(x=>x.Action).ToArray();
        return new(hits);
    }
}
