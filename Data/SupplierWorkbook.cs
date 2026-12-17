using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
namespace QuanLyKho.Data;

// Small text-only XLSX exchange, bounded before XML parsing. Never evaluates formulas.
public static class SupplierWorkbook
{
    public static readonly string[] Headers=["Tên nhà cung cấp","Nhóm NCC","Điện thoại","Email","Mã số thuế","Tên pháp lý","Kỳ hạn thanh toán (ngày)","Thời gian giao (ngày)","Địa chỉ văn phòng","Người liên hệ","Điện thoại liên hệ"];
    private static readonly XNamespace Ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    public static byte[] Write(IEnumerable<IReadOnlyList<string?>> rows)
    {
        using var output=new MemoryStream();
        using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true)){
            void Part(string path,string content){using var w=new StreamWriter(zip.CreateEntry(path).Open(),new UTF8Encoding(false));w.Write(content);}
            Part("[Content_Types].xml","""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>""");
            Part("_rels/.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Part("xl/workbook.xml","""<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="NhaCungCap" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            Part("xl/_rels/workbook.xml.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>""");
            var data=new XElement(Ns+"sheetData");int r=0;
            foreach(var row in rows){r++;var element=new XElement(Ns+"row",new XAttribute("r",r));int c=0;foreach(var value in row){c++;element.Add(new XElement(Ns+"c",new XAttribute("r",Column(c)+r),new XAttribute("t","inlineStr"),new XElement(Ns+"is",new XElement(Ns+"t",new XAttribute(XNamespace.Xml+"space","preserve"),value??""))));}data.Add(element);}
            Part("xl/worksheets/sheet1.xml",new XDocument(new XElement(Ns+"worksheet",data)).ToString());
        }
        return output.ToArray();
    }
    private static string Column(int number){string s="";while(number>0){number--;s=(char)('A'+number%26)+s;number/=26;}return s;}
    public static List<string[]> Read(Stream stream)
    {
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read,true);
        if(zip.Entries.Count>100||zip.Entries.Sum(e=>e.Length)>10_000_000)throw new InvalidDataException("File Excel quá lớn sau giải nén.");
        XDocument ReadXml(string name){var entry=zip.GetEntry(name)??throw new InvalidDataException("Không tìm thấy bảng dữ liệu trong Excel.");if(entry.Length>5_000_000)throw new InvalidDataException("Bảng Excel quá lớn.");using var input=entry.Open();using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=5_000_000});return XDocument.Load(reader);}
        string[] shared=zip.GetEntry("xl/sharedStrings.xml")is null?[]:ReadXml("xl/sharedStrings.xml").Descendants(Ns+"si").Select(x=>string.Concat(x.Descendants(Ns+"t").Select(t=>t.Value))).ToArray();
        var sheet=ReadXml("xl/worksheets/sheet1.xml");if(sheet.Descendants(Ns+"f").Any())throw new InvalidDataException("File nhập không được có công thức. Hãy dán dữ liệu dạng giá trị.");
        var result=new List<string[]>();
        foreach(var row in sheet.Descendants(Ns+"row")){
            var values=new string[Headers.Length];Array.Fill(values,"");
            foreach(var cell in row.Elements(Ns+"c")){
                string reference=(string?)cell.Attribute("r")??"";int col=0;foreach(char ch in reference.TakeWhile(char.IsLetter)){if(ch is <'A' or >'Z')throw new InvalidDataException("Tham chiếu ô không hợp lệ.");col=col*26+ch-'A'+1;if(col>1000)throw new InvalidDataException("Quá nhiều cột.");}
                if(col<1)throw new InvalidDataException("Ô Excel thiếu vị trí.");
                string value=(string?)cell.Element(Ns+"v")??"";
                if((string?)cell.Attribute("t")=="s"){if(!int.TryParse(value,out int i)||i<0||i>=shared.Length)throw new InvalidDataException("Nội dung ô Excel không hợp lệ.");value=shared[i];}
                else if((string?)cell.Attribute("t")=="inlineStr")value=string.Concat(cell.Descendants(Ns+"t").Select(t=>t.Value));
                if(value.Length>1000)throw new InvalidDataException("Nội dung ô vượt quá 1000 ký tự.");
                if(col<=values.Length)values[col-1]=value.Trim();else if(value.Length>0)throw new InvalidDataException("File có cột ngoài mẫu quy định.");
            }
            if(values.Any(v=>v.Length>0))result.Add(values);
            if(result.Count>201)throw new InvalidDataException("Mỗi lần chỉ nhập tối đa 200 NCC.");
        }
        if(result.Count<2||!result[0].SequenceEqual(Headers))throw new InvalidDataException("Tiêu đề không khớp hoặc file không có dữ liệu. Tải file mẫu để nhập.");
        return result.Skip(1).ToList();
    }
}
