import sys, zipfile, pathlib, xml.etree.ElementTree as ET
out=pathlib.Path(sys.argv[1]);out.mkdir(parents=True,exist_ok=True)
tag=sys.argv[2]
headers=['Tên nhà cung cấp','Nhóm NCC','Điện thoại','Email','Mã số thuế','Tên pháp lý','Kỳ hạn thanh toán (ngày)','Thời gian giao (ngày)','Địa chỉ văn phòng','Người liên hệ','Điện thoại liên hệ']
def write(name,rows,formula=False):
 ns='http://schemas.openxmlformats.org/spreadsheetml/2006/main'
 ET.register_namespace('',ns)
 root=ET.Element('{%s}worksheet'%ns);data=ET.SubElement(root,'{%s}sheetData'%ns)
 for i,row in enumerate([headers]+rows,1):
  r=ET.SubElement(data,'{%s}row'%ns,r=str(i))
  for j,value in enumerate(row):
   c=ET.SubElement(r,'{%s}c'%ns,r=chr(65+j)+str(i),t='inlineStr');inline=ET.SubElement(c,'{%s}is'%ns);ET.SubElement(inline,'{%s}t'%ns).text=str(value)
 if formula: ET.SubElement(c,'{%s}f'%ns).text='1+1'
 with zipfile.ZipFile(out/name,'w',zipfile.ZIP_DEFLATED) as z:
  z.writestr('xl/worksheets/sheet1.xml',ET.tostring(root,encoding='utf-8'))
write('valid.xlsx',[[f'Đối tác nhập Excel {tag}','Nhóm Excel','0901234567','excel@example.test','',f'Công ty Excel {tag}',30,3,'Địa chỉ minh họa Hà Nội','Nguyễn Lan','0912345678'],[f'Đối tác Excel thứ hai {tag}','Nhóm Excel','0900000008','','','',0,5,'','','']])
write('invalid.xlsx',[[f'Dòng phải rollback {tag}','','','','','','0','0','','',''],['','','khong-phai-so','email-sai','','','30','3','','','']])
write('formula.xlsx',[[f'Không được nhập công thức {tag}','','','','','','0','0','','','']],True)
