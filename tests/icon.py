from PIL import Image, ImageDraw
im=Image.new("RGBA",(256,256))
d=ImageDraw.Draw(im)
d.rounded_rectangle((0,0,255,255),58,"#161829")
d.rounded_rectangle((48,43,87,207),19,"#b7a1ff")
d.rounded_rectangle((48,169,206,207),19,"#b7a1ff")
d.polygon([(112,46),(212,99),(112,153)],"#72ebcc")
im.save("src/luma.ico",sizes=[(i,i) for i in [16,24,32,48,64,128,256]])
im.save("src/logo.png")
