# Draws the DockHub 2.0 logo: python3 logo.py <out> writes <out>.png (1024 px) and <out>.ico (16 to 256 px).
# The app icon is src/v2/App/DockHub/Assets/DockHub.ico, made with this.
import sys
from PIL import Image, ImageDraw, ImageFilter
S=1024
out=sys.argv[1]

def logo(S):
    img=Image.new("RGBA",(S,S),(0,0,0,0))
    # Background: rounded square with a diagonal blue to purple gradient.
    grad=Image.new("RGBA",(S,S))
    gp=grad.load()
    a=(0x3B,0x6E,0xF5); b=(0x8B,0x5C,0xF6)
    for y in range(S):
        for x in range(S):
            t=(x*0.45+y*0.55)/S
            gp[x,y]=tuple(int(a[i]+(b[i]-a[i])*t) for i in range(3))+(255,)
    mask=Image.new("L",(S,S),0)
    m=int(S*0.06)
    ImageDraw.Draw(mask).rounded_rectangle([m,m,S-m,S-m],radius=int(S*0.22),fill=255)
    img.paste(grad,(0,0),mask)
    # Soft light at the top.
    shine=Image.new("RGBA",(S,S),(255,255,255,0))
    al=Image.new("L",(1,S))
    for y in range(S):
        al.putpixel((0,y),max(0,int(48*(1-y/(S*0.6)))))
    al=al.resize((S,S))
    sm=Image.new("L",(S,S),0); sm.paste(al,(0,0),mask)
    shine.putalpha(sm)
    img=Image.alpha_composite(img,shine)
    # The dock: a frosted pill near the bottom with three app tiles, the middle one raised and lit.
    d=Image.new("RGBA",(S,S),(0,0,0,0)); dd=ImageDraw.Draw(d)
    px0,px1=S*0.17,S*0.83; py0,py1=S*0.60,S*0.80
    shadow=Image.new("RGBA",(S,S),(0,0,0,0))
    ImageDraw.Draw(shadow).rounded_rectangle([px0,py0+S*0.02,px1,py1+S*0.02],radius=(py1-py0)/2,fill=(20,10,60,55))
    shadow=shadow.filter(ImageFilter.GaussianBlur(S*0.02))
    img=Image.alpha_composite(img,shadow)
    dd.rounded_rectangle([px0,py0,px1,py1],radius=(py1-py0)/2,fill=(255,255,255,70),outline=(255,255,255,140),width=int(S*0.008))
    img=Image.alpha_composite(img,d)
    t=Image.new("RGBA",(S,S),(0,0,0,0)); td=ImageDraw.Draw(t)
    size=S*0.13; gap=S*0.045; cy=(py0+py1)/2
    xs=[S/2-size-gap-size/2, S/2-size/2, S/2+size/2+gap]
    for i,x in enumerate(xs):
        lift=S*0.07 if i==1 else 0
        top=cy-size/2-lift
        fill=(255,255,255,255) if i==1 else (255,255,255,205)
        td.rounded_rectangle([x,top,x+size,top+size],radius=size*0.28,fill=fill)
    # The open-app mark under the raised tile.
    td.ellipse([S/2-S*0.018,py1-S*0.045,S/2+S*0.018,py1-S*0.009],fill=(255,255,255,255))
    img=Image.alpha_composite(img,t)
    return img

big=logo(S)
big.save(out+".png")
sizes=[16,20,24,32,40,48,64,128,256]
big.save(out+".ico",sizes=[(s,s) for s in sizes])
for s in (16,32,48):
    big.resize((s,s),Image.LANCZOS).resize((s*8,s*8),Image.NEAREST).save(f"{out}-{s}.png")
