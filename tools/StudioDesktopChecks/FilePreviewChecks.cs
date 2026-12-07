using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentDesk;

internal static partial class Program {
    static async Task VerifyFilePreview(){
        var folder=Directory.CreateTempSubdirectory("agentdesk-preview-").FullName;
        Environment.SetEnvironmentVariable("LOCALAPPDATA",folder);
        string Sample(string name,string body){
            var address=Path.Combine(folder,name);File.WriteAllText(address,body);return address;
        }
        var plain=Sample("工作记录.txt","AgentDesk-preview-marker");
        var window=new FilePreviewWindow(plain){ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        window.Show();
        async Task Ready(string name,string check){
            await Until(()=>window.StatusText.Text!="正在打开文件…"&&window.StatusText.Text.Length>0,30000);
            if(window.StatusText.Text!="内容预览")throw new Exception(name+" failed: "+window.StatusText.Text);
            var read="""
                (()=>{const roots=[document];for(let i=0;i<roots.length;i++)
                    for(const el of roots[i].querySelectorAll('*'))if(el.shadowRoot)roots.push(el.shadowRoot);
                    const text=roots.map(r=>(r.body||r).textContent).join('');
                    const elements=s=>roots.flatMap(r=>Array.from(r.querySelectorAll(s)));
                """+check+"})()";
            for(int i=0;i<75;i++){
                if(await window.Browser.CoreWebView2.ExecuteScriptAsync(read)=="true"){Console.WriteLine("Preview rendered "+name);return;}
                await Task.Delay(100);
            }
            var state=await window.Browser.CoreWebView2.ExecuteScriptAsync("document.body.innerText");
            throw new Exception("Missing rendered content in "+name+" "+state);
        }
        try{
            await Ready("text","return text.includes('AgentDesk-preview-marker');");
            await VerifyEditors(window,folder);
            var png=Path.Combine(folder,"preview.png");
            var bitmap=BitmapSource.Create(16,16,96,96,PixelFormats.Gray8,null,new byte[16*16],16);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var file=File.Create(png))encoder.Save(file);
            await window.OpenFile(png);
            await Ready("PNG","return elements('img').some(e=>e.naturalWidth>10);");
            var zipPath=Path.Combine(folder,"交付.zip");
            using(var zip=ZipFile.Open(zipPath,ZipArchiveMode.Create))zip.CreateEntryFromFile(plain,"workspace-notes.txt");
            await window.OpenFile(zipPath);await Ready("ZIP","return text.includes('workspace-notes.txt');");
            var doc=Path.Combine(folder,"设计.docx");
            using(var zip=ZipFile.Open(doc,ZipArchiveMode.Create)){
                void Part(string name,string xml){using var w=new StreamWriter(zip.CreateEntry(name).Open());w.Write(xml);}
                Part("[Content_Types].xml","""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>""");
                Part("_rels/.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>""");
                Part("word/document.xml","""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>DOCX-preview-marker</w:t></w:r></w:p><w:sectPr/></w:body></w:document>""");
            }
            await window.OpenFile(doc);await Ready("DOCX","return text.includes('DOCX-preview-marker');");
            var sheet=Path.Combine(folder,"验收表.xlsx");
            using(var zip=ZipFile.Open(sheet,ZipArchiveMode.Create)){
                void Part(string name,string xml){using var w=new StreamWriter(zip.CreateEntry(name).Open());w.Write(xml);}
                Part("[Content_Types].xml","""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>""");
                Part("_rels/.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
                Part("xl/workbook.xml","""<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="XLSX-marker" sheetId="1" r:id="rId1"/></sheets></workbook>""");
                Part("xl/_rels/workbook.xml.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>""");
                Part("xl/worksheets/sheet1.xml","""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1"><v>42</v></c></row></sheetData></worksheet>""");
            }
            await window.OpenFile(sheet);await Ready("XLSX","return text.includes('XLSX-marker');");
            var pdf=Sample("draw.pdf",CreatePdf());
            await window.OpenFile(pdf);await Ready("PDF","return elements('canvas').some(e=>e.width>10&&e.height>10);");
            var model=Sample("triangle.obj","o Triangle\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
            await window.OpenFile(model);await Ready("OBJ","return elements('.model-viewer canvas').some(e=>e.width>0)&&elements('.model-state.error').length===0;");
            var wav=Path.Combine(folder,"sound.wav");
            using(var output=new BinaryWriter(File.Create(wav),Encoding.ASCII)){
                output.Write("RIFF"u8);output.Write(8036);output.Write("WAVEfmt "u8);output.Write(16);
                output.Write((short)1);output.Write((short)1);output.Write(8000);output.Write(8000);
                output.Write((short)1);output.Write((short)8);output.Write("data"u8);output.Write(8000);
                output.Write(Enumerable.Repeat((byte)128,8000).ToArray());
            }
            await window.OpenFile(wav);await Ready("WAV","return elements('audio').some(e=>e.duration===1);");
            await window.Browser.CoreWebView2.ExecuteScriptAsync("fetch(document.querySelector('audio').src,{headers:{Range:'bytes=8-11'}}).then(async r=>window.rangeProbe=r.status===206 && await r.text()==='WAVE').catch(()=>window.rangeProbe=false)");
            await WaitForScript("rangeProbe","Audio range request");
            var binary=Path.Combine(folder,"模型.private");var bytes=new byte[1300];bytes[512]=0xAC;File.WriteAllBytes(binary,bytes);
            await window.OpenFile(binary);
            await Until(()=>window.HexText.Text.Contains("00000000")&&window.BytePanel.Visibility==Visibility.Visible);
            await window.ReadPage(1);
            if(!window.HexText.Text.StartsWith("00000200   AC"))throw new Exception("Wrong binary page");
            var html=Sample("source.html","<script>window.previewCanary=1;</script><p>只读源码</p>");
            await window.OpenFile(html);await Ready("HTML source","return text.includes('window.previewCanary=1') && window.previewCanary===undefined;");
            await window.Browser.CoreWebView2.ExecuteScriptAsync("fetch('https://example.org/preview-check').then(r=>window.offlineProbe=r.status===403).catch(()=>window.offlineProbe=true)");
            await WaitForScript("offlineProbe","Network blocked");
            var large=Path.Combine(folder,"large.pdf");
            using(var file=File.Create(large))file.SetLength(128L*1024*1024+1);
            await window.OpenFile(large);await Until(()=>window.BytePanel.Visibility==Visibility.Visible && window.StatusText.Text.Contains("内存上限"));
        }finally{window.Close();}

        async Task WaitForScript(string property,string label){
            for(int i=0;i<100;i++){
                var value=await window.Browser.CoreWebView2.ExecuteScriptAsync("window."+property);
                if(value=="true"){Console.WriteLine(label);return;}
                if(value=="false")break;
                await Task.Delay(50);
            }
            throw new Exception(label+" failed");
        }
    }

    static string CreatePdf(){
        var pdf=new StringBuilder("%PDF-1.4\n");
        string draw="1 0 0 rg 10 10 100 80 re f\n";
        string[] objects=["<< /Type /Catalog /Pages 2 0 R >>","<< /Type /Pages /Count 1 /Kids [3 0 R] >>","<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 150] /Resources << >> /Contents 4 0 R >>",$"<< /Length {draw.Length} >>\nstream\n{draw}endstream"];
        var offsets=new List<int>();
        foreach(var part in objects){offsets.Add(pdf.Length);pdf.Append($"{offsets.Count} 0 obj\n{part}\nendobj\n");}
        int start=pdf.Length;
        pdf.Append($"xref\n0 {objects.Length+1}\n0000000000 65535 f \n");
        foreach(int pos in offsets)pdf.Append($"{pos:D10} 00000 n \n");
        return pdf.Append($"trailer\n<< /Size {objects.Length+1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n").ToString();
    }
}
