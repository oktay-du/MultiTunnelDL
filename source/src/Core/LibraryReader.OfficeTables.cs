using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal sealed partial class LibraryReader
{
    private sealed record OfficeRelationship(string Kind,string Part);
    private Dictionary<string,OfficeRelationship> PartRelationships(string parent)
    {
        int slash=parent.LastIndexOf('/');
        string relation=parent[..(slash+1)]+"_rels/"+parent[(slash+1)..]+".rels";
        var result=new Dictionary<string,OfficeRelationship>(StringComparer.Ordinal);
        if(!entries.ContainsKey(relation))return result;
        foreach(var item in ReadXml(relation,MaxXml).Elements())
        {
            if(item.Name.LocalName!="Relationship"||(string?)item.Attribute("TargetMode")=="External")continue;
            string? id=(string?)item.Attribute("Id"),type=(string?)item.Attribute("Type"),target=(string?)item.Attribute("Target");
            if(id==null||type==null||target==null||target.Length>1024||target.Contains('#')||target.Contains('?')||
                target.StartsWith("//"))continue;
            const string transitional="http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
            const string strict="http://purl.oclc.org/ooxml/officeDocument/relationships/";
            string? kind=type.StartsWith(transitional,StringComparison.Ordinal)?type[transitional.Length..]:
                type.StartsWith(strict,StringComparison.Ordinal)?type[strict.Length..]:null;
            if(kind==null)continue;
            string? path=target.StartsWith('/')?Uri.UnescapeDataString(target[1..]):Relative(parent,target);
            if(path==null||!SafeEntry(path)||!entries.ContainsKey(path))continue;
            if(!result.TryAdd(id,new(kind,path)))throw new FormatException(I18n.Diagnostic("Dual Office document relationship.", "d8cc3ae0260e"));
        }
        return result;
    }
    private static string? RelationshipId(XElement element)=>
        element.Attributes().FirstOrDefault(attribute=>attribute.Name.LocalName=="id"&&
            attribute.Name.NamespaceName is ("http://schemas.openxmlformats.org/officeDocument/2006/relationships" or
                "http://purl.oclc.org/ooxml/officeDocument/relationships"))?.Value;
    private static string CellText(string value)=>value.Replace("\r"," ").Replace("\n"," ").Replace("\t"," ").Trim();

    private Chapter[] SpreadsheetDocument(CancellationToken token)
    {
        string mainPart=OfficeMainPart("xl/workbook.xml");
        var workbook=ReadXml(mainPart,MaxXml);
        XNamespace s=workbook.Name.Namespace;
        if(workbook.Name.LocalName!="workbook"||s.NamespaceName is not
            ("http://schemas.openxmlformats.org/spreadsheetml/2006/main" or "http://purl.oclc.org/ooxml/spreadsheetml/main"))
            throw new FormatException(I18n.Diagnostic("Invalid SpreadsheetML workbook.", "24c611393cbf"));
        var relations=PartRelationships(mainPart);
        var strings=relations.Values.Where(value=>value.Kind=="sharedStrings").Take(2).ToArray();
        if(strings.Length>1)throw new FormatException(I18n.Diagnostic("Ambiguous common cell texts.", "c8dd1ebbbabc"));
        string Rich(XElement element)=>string.Concat(element.Descendants(s+"t")
            .Where(node=>!node.Ancestors(s+"rPh").Any()).Select(node=>node.Value));
        var shared=strings.Length==0?[]:ReadXml(strings[0].Part,MaxXml).Elements(s+"si").Take(100001).Select(Rich).ToArray();
        if(shared.Length>100000)throw new FormatException(I18n.Diagnostic("The common text table is too extensive.", "17992c6f86c9"));
        if(entries.ContainsKey("docProps/core.xml"))Metadata=OfficeMetadata(ReadXml("docProps/core.xml",MaxXml));
        var sections=new TextSections(token);
        int sheet=0,cells=0;
        foreach(var entry in workbook.Element(s+"sheets")?.Elements(s+"sheet")??[])
        {
            token.ThrowIfCancellationRequested();
            if(++sheet>500)throw new FormatException(I18n.Diagnostic("Too many worksheets for internal text view.", "b12baa92c33e"));
            string relationship=RelationshipId(entry)??"";
            string title=TvLibrary.Title((string?)entry.Attribute("name"),150);
            if(title=="")title="Table "+sheet;
            if((string?)entry.Attribute("state") is "hidden" or "veryHidden")title+=" · Hidden out";
            sections.Add(title,true);
            if(!relations.TryGetValue(relationship,out var link)||link.Kind!="worksheet")
            {
                sections.Add("No local worksheet with cell texts.");
                continue;
            }
            var xml=ReadXml(link.Part,MaxXml);
            var sheetData=xml.Element(s+"sheetData");
            if(sheetData==null)continue;
            int rowNumber=0;
            foreach(var row in sheetData.Elements(s+"row"))
            {
                token.ThrowIfCancellationRequested();
                int logicalRow=int.TryParse((string?)row.Attribute("r"),NumberStyles.None,CultureInfo.InvariantCulture,out int parsed)&&
                    parsed is >0 and <=1048576?parsed:rowNumber+1;
                rowNumber=logicalRow;
                var line=new StringBuilder();
                int column=0;
                foreach(var cell in row.Elements(s+"c"))
                {
                    if(++cells>150000)throw new FormatException(I18n.Diagnostic("Too many cells for internal text view.", "c3c5968ef40f"));
                    column++;
                    if((column&127)==0)token.ThrowIfCancellationRequested();
                    string? reference=(string?)cell.Attribute("r");
                    string address=reference!=null&&reference.Length<=16&&reference.All(char.IsAsciiLetterOrDigit)?
                        reference:ColumnName(column)+logicalRow;
                    string? type=(string?)cell.Attribute("t");
                    string value=cell.Element(s+"v")?.Value??"";
                    if(type=="s")
                    {
                        if(!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int index)||index<0||index>=shared.Length)
                            throw new FormatException(I18n.Diagnostic("A cell does not reference any existing text.", "e691efc1693f"));
                        value=shared[index];
                    }
                    else if(type=="inlineStr"&&cell.Element(s+"is") is {} inline)value=Rich(inline);
                    else if(type=="b")value=value=="1"?"TRUE":value=="0"?"Wrong":value;
                    string formula=cell.Element(s+"f")?.Value??"";
                    value=CellText(value);
                    if(value.Length==0&&formula.Length>0)value="="+CellText(formula)+" (no stored result value)";
                    if(value.Length==0)continue;
                    if(value.Length>32768)throw new FormatException(I18n.Diagnostic("A cell contains too much text.", "138a104828f6"));
                    if(line.Length>0)line.Append("    ");
                    line.Append(address).Append(" = ").Append(value);
                    if(line.Length>MaxXml)throw new FormatException(I18n.Diagnostic("A row of tables is too large.", "e4da6695ad9b"));
                }
                sections.Add(line.ToString());
            }
        }
        return sections.Finish();
    }
    private static string ColumnName(long value)
    {
        if(value is <1 or >16384)return "Column"+value+"-";
        string column="";
        while(value>0){value--;column=(char)('A'+value%26)+column;value/=26;}
        return column;
    }

    private Chapter[] PresentationDocument(CancellationToken token)
    {
        string mainPart=OfficeMainPart("ppt/presentation.xml");
        var presentation=ReadXml(mainPart,MaxXml);
        XNamespace p=presentation.Name.Namespace;
        XNamespace a=p.NamespaceName=="http://purl.oclc.org/ooxml/presentationml/main"?
            "http://purl.oclc.org/ooxml/drawingml/main":"http://schemas.openxmlformats.org/drawingml/2006/main";
        if(presentation.Name.LocalName!="presentation"||p.NamespaceName is not
            ("http://schemas.openxmlformats.org/presentationml/2006/main" or "http://purl.oclc.org/ooxml/presentationml/main"))
            throw new FormatException(I18n.Diagnostic("Invalid PresentationML file.", "35d2d65ae533"));
        if(entries.ContainsKey("docProps/core.xml"))Metadata=OfficeMetadata(ReadXml("docProps/core.xml",MaxXml));
        var relations=PartRelationships(mainPart);
        var sections=new TextSections(token);
        int number=0;
        string Paragraph(XElement paragraph)
        {
            var result=new StringBuilder();
            foreach(var item in paragraph.Descendants())
            {
                if(item.Name==a+"t")result.Append(item.Value);
                else if(item.Name==a+"br")result.AppendLine();
            }
            return result.ToString();
        }
        foreach(var item in presentation.Element(p+"sldIdLst")?.Elements(p+"sldId")??[])
        {
            token.ThrowIfCancellationRequested();
            if(++number>1000)throw new FormatException(I18n.Diagnostic("Too many slides for internal text view.", "6eb0e3ee3b52"));
            string relationship=RelationshipId(item)??"";
            if(!relations.TryGetValue(relationship,out var link)||link.Kind!="slide")
                throw new FormatException(I18n.Diagnostic("A presentation slide is missing.", "f9ee9016f3e6"));
            var slide=ReadXml(link.Part,MaxXml);
            var tree=slide.Element(p+"cSld")?.Element(p+"spTree");
            var titleShape=tree?.Descendants(p+"sp").FirstOrDefault(shape=>shape.Descendants(p+"ph")
                .Any(ph=>(string?)ph.Attribute("type") is "title" or "ctrTitle"));
            string title=TvLibrary.Title(titleShape?.Descendants(a+"t").FirstOrDefault()?.Value,130);
            sections.Add("Film "+number+(title!=""?" · "+title:""),true);
            if(tree!=null)
                foreach(var paragraph in tree.Descendants(a+"p"))sections.Add(Paragraph(paragraph));
            var notes=PartRelationships(link.Part).Values.Where(value=>value.Kind=="notesSlide").Take(2).ToArray();
            if(notes.Length==1)
            {
                var note=ReadXml(notes[0].Part,MaxXml);
                var bodies=note.Descendants(p+"sp").Where(shape=>shape.Descendants(p+"ph")
                    .Any(ph=>(string?)ph.Attribute("type")=="body")).ToArray();
                if(bodies.Length>0)
                {
                    sections.Add("Sprechernotizen");
                    foreach(var paragraph in bodies.SelectMany(shape=>shape.Descendants(a+"p")))sections.Add(Paragraph(paragraph));
                }
            }
        }
        return sections.Finish();
    }

    private Chapter[] OdfSpreadsheet(CancellationToken token)
    {
        XNamespace table="urn:oasis:names:tc:opendocument:xmlns:table:1.0";
        XNamespace text="urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        XNamespace office="urn:oasis:names:tc:opendocument:xmlns:office:1.0";
        var body=OdfBody("spreadsheet");var sections=new TextSections(token);
        int sheet=0,storedCells=0;
        static long Repetitions(XElement node,XName name)=>long.TryParse((string?)node.Attribute(name),
            NumberStyles.None,CultureInfo.InvariantCulture,out long count)&&count is >0 and <=1000000000?count:1;
        foreach(var tab in body.Elements(table+"table"))
        {
            token.ThrowIfCancellationRequested();
            if(++sheet>500)throw new FormatException(I18n.Diagnostic("Too many OpenDocument tables.", "d54e9e1b465f"));
            string name=TvLibrary.Title((string?)tab.Attribute(table+"name"),180);
            sections.Add(name!=""?name:"Table "+sheet,true);
            long rowNumber=1;
            foreach(var row in tab.Descendants(table+"table-row").Where(row=>row.Ancestors(table+"table").FirstOrDefault()==tab))
            {
                token.ThrowIfCancellationRequested();
                long repeats=Repetitions(row,table+"number-rows-repeated"),column=1;
                var line=new StringBuilder();
                foreach(var cell in row.Elements().Where(cell=>cell.Name==table+"table-cell"||cell.Name==table+"covered-table-cell"))
                {
                    if(++storedCells>150000)throw new FormatException(I18n.Diagnostic("Too many stored table cells.", "90c6c8709961"));
                    long repeated=Repetitions(cell,table+"number-columns-repeated");
                    string value=string.Join(" ",cell.Elements(text+"p").Select(OdfParagraph));
                    if(value.Length==0)value=(string?)cell.Attribute(office+"string-value")??(string?)cell.Attribute(office+"value")??
                        (string?)cell.Attribute(office+"date-value")??(string?)cell.Attribute(office+"time-value")??
                        (string?)cell.Attribute(office+"boolean-value")??"";
                    if(value.Length==0&&(string?)cell.Attribute(table+"formula") is {Length:>0} formula)
                        value=formula+" (no stored result value)";
                    value=CellText(value);
                    if(value.Length>32768)throw new FormatException(I18n.Diagnostic("An OpenDocument cell contains too much text.", "378bbdd0ad30"));
                    if(value.Length>0)
                    {
                        if(line.Length>0)line.Append("    ");
                        line.Append(ColumnName(column)).Append(rowNumber);
                        if(repeated>1)line.Append(" bis ").Append(ColumnName(column+repeated-1)).Append(rowNumber);
                        line.Append(" = ").Append(value);
                        if(line.Length>MaxXml)throw new FormatException(I18n.Diagnostic("A row of tables is too large.", "e4da6695ad9b"));
                    }
                    column=checked(column+repeated);
                }
                if(line.Length>0)
                {
                    if(repeats>1)line.Append(" (Repeated line): ").Append(repeats).Append(")");
                    sections.Add(line.ToString());
                }
                rowNumber=checked(rowNumber+repeats);
            }
        }
        return sections.Finish();
    }

    private Chapter[] OdfPresentation(CancellationToken token)
    {
        XNamespace draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
        XNamespace text="urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        XNamespace presentation="urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";
        var body=OdfBody("presentation");var sections=new TextSections(token);
        int number=0;
        foreach(var page in body.Elements(draw+"page"))
        {
            token.ThrowIfCancellationRequested();
            if(++number>1000)throw new FormatException(I18n.Diagnostic("Too many OpenDocument slides.", "a17277bd7726"));
            string name=TvLibrary.Title((string?)page.Attribute(draw+"name"),130);
            sections.Add("Film "+number+(name!=""?" · "+name:""),true);
            var paragraphs=page.Descendants().Where(x=>x.Name==text+"p"||x.Name==text+"h").ToArray();
            foreach(var paragraph in paragraphs.Where(x=>!x.Ancestors(presentation+"notes").Any()))
                sections.Add(OdfParagraph(paragraph));
            var notes=paragraphs.Where(x=>x.Ancestors(presentation+"notes").Any()).ToArray();
            if(notes.Length>0)
            {
                sections.Add("Sprechernotizen");
                foreach(var note in notes)sections.Add(OdfParagraph(note));
            }
        }
        return sections.Finish();
    }
}
