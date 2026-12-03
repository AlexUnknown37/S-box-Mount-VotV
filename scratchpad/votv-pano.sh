#!/bin/bash
# votv-pano.sh <name> [step px]  Four views (ahead, right, behind, left) stitched into one strip; ends facing ahead again.
cd /c/Users/alexi/.t3/projects/sbox-mounting; D=build/verification/coord-real
name=$1; step=${2:-288}
for i in 0 1 2 3; do
  um win shot --exe VotV-Win64-Shipping.exe $D/$name-$i.png --scale 0.4 >/dev/null 2>&1
  um win drive --proc VotV-Win64-Shipping focus "rel $step 0" >/dev/null 2>&1; sleep 0.5
done
python - <<PY
from PIL import Image
ims=[Image.open(r'$D/$name-%d_small.png'%i) for i in range(4)]
w,h=ims[0].size
o=Image.new('RGB',(w*2,h*2))
for i,im in enumerate(ims): o.paste(im,((i%2)*w,(i//2)*h))
o.save(r'$D/$name.png')
PY
rm -f $D/$name-?.png $D/$name-?_small.png
echo $D/$name.png
