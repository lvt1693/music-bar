# Tự làm kiểu lời cho MusicBar

> **Bản mới, có hình chạy thật cho từng ví dụ:** [https://musicbar.truclv.com/guide/lyrics](https://musicbar.truclv.com/guide/lyrics) (tiếng Việt và English).

Kiểu lời là cách lời bài hát hiện lên **phía trên taskbar**: chữ gì, nằm đâu, vào ra thế nào, hát tới đâu thì sáng
tới đó, có con vật nào nhảy theo từng chữ không. Bạn tự làm được hết, rồi gửi lên kho cho người khác dùng.

Có bốn mức, chọn mức nào cũng ra đồ đẹp, và trộn với nhau được:

1. **Không cần code:** ghi vài dòng khai báo chữ, thả thêm ảnh, SVG, Lottie, font của bạn. Chữ rơi từ cây xuống, bay
   từ góc màn hình về, kết sẵn trên cành chờ tới lượt: đều chỉ là khai báo.
2. **Thêm shader:** vẽ nền, khói, sao, sóng nhạc bằng HLSL như [skin](skins.md).
3. **Shader đọc chữ:** lấy chính dòng chữ (và từng ký tự) làm chất liệu: chữ cháy, chữ tan, chữ thành nước.
4. **[Tự điều khiển từng chữ](#điều-khiển-từng-chữ-letter):** viết một hàm `letter()` là toàn quyền với từng ký tự: nằm
   đâu, xoay, to nhỏ, màu gì, bay ra trước hay khuất ra sau. Quỹ đạo, trọng lực, bầy cá, đoàn tàu... nghĩ ra được là làm được.

Kiểu lời chỉ vẽ được, không đọc file ngoài thư mục của nó và không vào mạng, nên nhận của người khác cũng an toàn.
Cần MusicBar 2.2 trở lên, lời có mốc thời gian và taskbar nằm ngang.

**Cài:** Cài đặt → Lời bài hát → **Nhập kiểu lời…**, chọn file `.hlsl`. Kiểu của bạn nằm chung với các kiểu có sẵn,
rê chuột vào là chạy thử. Sửa file rồi lưu là MusicBar tự nạp lại, không cần tắt mở.

**Xem mẫu:** bấm **Lấy kiểu mẫu** ở trang đó là có bảy kiểu nằm sẵn trong thư mục Skins, mở file ra là thấy cách làm
(cũng xem được ở [skins/lyrics](../skins/lyrics)):

| Mẫu | Học được gì |
|---|---|
| Phụ đề triệu view | cả kiểu chỉ có một dòng khai báo: từng cụm ba chữ, viền dày, chữ đang hát đổi màu và phồng lên |
| Bóng nhảy | một con Lottie nhảy theo từng chữ, chạm chữ nào thì nhún chữ đó |
| Cây rơi chữ | không code: chữ kết trên cành đào, hát tới chữ nào chữ đó chao xuống như lá; cây là SVG, cánh hoa là Lottie |
| Phụ đề phim | bảng tên bài lúc mở đầu, hình SVG, câu kế tiếp, đoạn nhạc dạo |
| Chữ đựng nước | shader đọc từng ký tự: hát tới đâu nước dâng tới đó, màu lấy từ ảnh bìa |
| Chữ cháy | shader nhớ khung hình trước để lửa bay lên, có quầng sáng |
| Vành đai lời ca | `letter()`: ảnh bìa hóa hành tinh, lời quấn quanh như vành đai sao Thổ, chữ khuất ra sau rồi vòng ra trước |

Trên kho còn ba kiểu có sẵn của app được viết lại bằng đúng định dạng này: **Tin nhắn** (bốn câu gần nhất tự xếp chồng, bong
bóng vẽ bằng shader, dùng `textBox`), **Băng giấy máy chữ** (chữ chạy trên băng giấy dài hơn sân khấu) và **Bảng lật sân
bay** (từng ô lật, dùng `l.memory`). Áp dụng rồi bấm **Sửa** là mở file ra xem được, lấy ý tưởng làm kiểu của bạn.

> Nhờ AI làm? Kéo xuống [Nhờ AI viết kiểu lời](#nhờ-ai-viết-kiểu-lời), có sẵn câu lệnh để dán.

---

## Ví dụ ngắn nhất

```hlsl
//! name: Hồng phấn
//! author: Tên bạn
//! kind: lyrics
//! description: Chữ trắng, hát tới đâu hồng tới đó
//! stage: 900x90 center
//! text: line size=34 font=Montserrat weight=700 color=white sung=#FF6B9A sing=fill outline=2,#2B1020 in=rise,0.35,word
//! text: next y=14 size=15 color=#FFFFFF99
```

Vậy là đủ một kiểu lời, không có dòng code nào. Các dòng `//!` phải nằm trong 40 dòng đầu của file.

## Sân khấu: `//! stage:`

`//! stage: <rộng>x<cao> [center|player] [bar]`

- Đơn vị là pixel ở mức phóng 100%. Rộng 200 đến 1920, hoặc ghi `full` (hết bề ngang màn hình): `fullx120`.
  Cao 24 đến 240. Không ghi thì là `900x120 center`.
- `center`: nằm giữa màn hình. `player`: nằm ngay trên trình phát nhạc.
- `bar`: sân khấu thò luôn xuống khoảng trống trên taskbar, đúng chỗ lời vẫn nằm khi không có kiểu nào ở trên: ô nhập
  tin nhắn, phím đàn hứng nốt rơi, mặt nước bên dưới con thuyền. Xem [Xuống tới taskbar](#xuống-tới-taskbar-bar). Cần
  MusicBar 2.3.
- Càng thấp càng ít che màn hình. Đa số kiểu đẹp nằm trong 60 đến 130.
- Người dùng chỉnh được cỡ hiển thị từ 60% đến 160%, mọi thứ to nhỏ theo cùng nhau, bạn không phải lo.

Vị trí trong sân khấu: `x` từ 0 (mép trái) đến 1 (mép phải); `y` là khoảng cách từ **mép taskbar** lên tới giữa món
đồ, đơn vị pixel.

### Xuống tới taskbar: `bar`

Chiều cao bạn ghi vẫn là phần **phía trên** taskbar; phần nằm trên taskbar được cộng thêm, dày bằng taskbar của người dùng
(thường 48, có máy chỉ 32). Trên đó còn bao nhiêu chỗ là tùy máy, nên hỏi chứ đừng đoán:

| Tên | Ý nghĩa |
|---|---|
| `barBox()` | khoảng trống được vẽ trên taskbar: `float4(trái, trên, phải, dưới)` theo `uv`. Bằng 0 hết khi taskbar không còn chỗ |
| `barHeight()` | taskbar dày bao nhiêu, pixel. 0 khi không có chỗ |

- `y=bar` ở dòng chữ là giữa taskbar, dày mỏng gì cũng đúng, và `x`, `width` của dòng đó tính theo khoảng trống trên taskbar
  nên chữ không bao giờ đè lên icon. Ghi số âm cũng được: `y=-20` là dưới mép taskbar 20 pixel.
- **Chỉ nằm trong taskbar:** ghi chiều cao bằng 0, `//! stage: 460x0 bar`. Kiểu này không có gì ở trên nên cửa sổ có mở to
  cũng không che mất. Chỗ trống ngắn hơn bề rộng bạn ghi thì sân khấu tự ngắn lại cho vừa; `fullx0 bar` là lấy hết chỗ trống.
- Taskbar chật kín icon thì `barHeight()` bằng 0 và sân khấu chỉ còn phần trên: nhớ cho món đồ đó một chỗ đứng khác. Kiểu
  chỉ nằm trong taskbar thì khỏi lo, lúc đó lời tự hiện như bình thường.
- Vẽ gì xuống đó thì chuột vẫn bấm xuyên qua, và người ta vẫn cần đọc được taskbar: vẽ gọn trong `barBox()` thôi.

Lời chạy gọn trong taskbar, bốn dòng, không cần code:

```hlsl
//! name: Nằm trong taskbar
//! kind: lyrics
//! stage: 460x0 bar
//! text: line size=17 font=Lexend weight=700 color=#FFFFFF90 sung=#FFD166>#FF6B6B sing=fill pop=0.12 in=rise,0.3,word shadow=none
```

## Chữ: `//! text:`

`//! text: <chữ gì> [front|back|shader] khóa=giá-trị ...`, tối đa 8 dòng. Dòng ghi sau nằm đè lên dòng ghi trước.

**Chữ gì:**

| Ghi | Là |
|---|---|
| `line` | câu đang hát |
| `next`, `prev` | câu kế tiếp, câu vừa xong |
| `line+2`, `line-2` | câu cách đó hai câu (tới 4) |
| `word` | chữ đang hát. Thêm `count=3` để hiện từng cụm ba chữ, kiểu phụ đề TikTok |
| `sub` | phiên âm của câu đang hát, khi người dùng bật phiên âm |
| `title`, `artist` | tên bài, ca sĩ |
| `"ON AIR"` | chữ cố định bạn tự ghi |

**Chỗ đứng:**

| Khóa | Ý nghĩa | Mặc định |
|---|---|---|
| `x`, `y` | vị trí | `x=0.5`, `y` ở giữa sân khấu |
| `align` | `left`, `center`, `right`: mép nào của chữ nằm ở `x` | `center` |
| `size` | cỡ chữ | 32 |
| `width` | bề ngang tối đa: từ 0 đến 1 là phần sân khấu, lớn hơn 1 là pixel (dòng có `move` thì được rộng hơn cả sân khấu, tới 1920) | 0.94 |
| `lines` | câu dài được xuống mấy dòng (1 đến 3). Vẫn dài thì chữ tự nhỏ lại | 1 |
| `spacing` | giãn chữ, pixel | 0 |
| `leading` | giãn dòng, 1 là bình thường | 1.1 |
| `rotate` | xoay, độ | 0 |
| `arc` | uốn cong theo cung tròn bán kính này (âm thì cong xuống) | không |
| `random` | `x,y,độ`: mỗi câu lệch ngẫu nhiên tối đa chừng này | không |

**Vẻ ngoài:**

| Khóa | Ý nghĩa | Mặc định |
|---|---|---|
| `font` | `user` (font người dùng chọn), một font có sẵn, hoặc file font của bạn: `font=chu-viet.ttf` | `user` |
| `weight`, `italic` | độ đậm 100 đến 900; chữ nghiêng | 700 |
| `case` | `upper`, `lower` | giữ nguyên |
| `color` | màu chữ chưa hát | `white` |
| `sung` | màu chữ đã hát | như `color` |
| `now` | màu của riêng chữ đang hát | như `sung` |
| `outline` | `dày,màu` | không |
| `glow` | `tỏa,màu` | không |
| `shadow` | `ngang,dọc,nhòe,màu` | `0,1.5,3,#00000099` (`shadow=none` để bỏ) |
| `sung-outline`, `sung-glow` | viền và quầng sáng riêng cho phần đã hát | như trên |
| `opacity`, `blend` | độ rõ 0 đến 1; cách hòa màu, như ở layer | 1, `normal` |

Font có sẵn (đủ tiếng Việt): `Be-Vietnam-Pro`, `Lexend`, `Montserrat`, `Quicksand`, `Nunito`, `Comfortaa`,
`Playfair-Display`, `Lora`, `Dancing-Script`, `Pacifico`, `IBM-Plex-Mono`. Các font này đậm nhất tới 700; muốn đậm hơn thì
kèm file font của bạn. Font thiếu chữ Hàn, Nhật, Trung, Thái, Ả Rập hay emoji thì MusicBar tự mượn font của Windows.

**Màu** ghi `#RRGGBB`, `#RRGGBBAA`, `white`, `black`, `none` (trong suốt), hoặc `A`, `B`, `C` (ba màu lấy từ ảnh bìa,
đổi theo bài; `A80` là màu A trong mờ một nửa). Chuyển màu trên xuống dưới: `#FFF3B0>#FF5F6D`, ba màu cũng được. Chuyển từ trái sang phải: `A>>C`.

**Lúc đang hát:**

| Khóa | Ý nghĩa |
|---|---|
| `sing=fill` | tô dần từ trái sang phải như karaoke (mặc định khi có `sung`) |
| `sing=word`, `sing=char` | sáng từng chữ, từng ký tự |
| `sing=none` | không đổi màu |
| `jump=8` | chữ đang hát nhảy lên 8 pixel |
| `pop=0.2` | chữ đang hát phồng thêm 20% |
| `by=char` | `jump` và `pop` tính theo từng ký tự thay vì từng chữ |
| `wave=4,2` | chữ dập dềnh cao 4 pixel, mỗi nhịp 2 giây |
| `shake=1.5` | chữ rung |
| `beat=0.08` | cả câu phồng theo nhịp trống |

Muốn chữ chỉ hiện khi hát tới: `in=pop,0.2,sung`, hoặc `color=none sung=white sing=word` nếu không cần nó nảy ra.

**Vào và ra:** `in=<kiểu>,<giây>,<theo gì>` và `out=...`. Mặc định `in=fade,0.3,all` và `out=fade,0.2,all`.

- Kiểu: `fade`, `rise` (dưới lên), `drop` (trên xuống), `left`, `right`, `pop` (nảy ra), `grow`, `shrink`, `flip`,
  `spin`, `scatter` (từ tứ phía bay về), `fall` (chao xuống như lá), `type` (gõ máy chữ), `none`.
- Theo gì: `all` cả câu, `word` từng chữ một, `char` từng ký tự một, `sung` (chỉ cho `in`): hát tới chữ nào chữ đó mới vào.
  `in=fall,1.2,sung,char` là từng ký tự, chạm chỗ đúng lúc được hát.

**Bay từ đâu tới, bay đi đâu:** chữ không phải chỉ nhích quanh chỗ đứng, cho nó đi từ bất kỳ đâu trên sân khấu:

| Khóa | Ý nghĩa |
|---|---|
| `from=x,y,ngang,dọc,cỡ` | nơi chữ xuất phát: `x` từ 0 đến 1, `y` là độ cao; chữ tỏa ra quanh đó tối đa `ngang` và `dọc` pixel, mỗi chữ một chỗ, không chồng nhau; `cỡ` là to nhỏ lúc ở đó (1 là như thường). Ví dụ `from=0.54,118,370,13,0.68` |
| `to=x,y,ngang,dọc,cỡ` | nơi chữ bay tới lúc ra |
| `hang=2` | chữ có mặt sẵn ở `from` từ 2 giây trước câu của nó, tới lượt mới bay về. Tối đa 6 |
| `stay=1` | hết câu còn nán lại 1 giây rồi mới ra. `stay=next` là ở lại tới khi câu sau lên, nghỉ bao lâu cũng vậy |

`from` đi với kiểu vào nào cũng được: `in=fade,0.8,sung,char from=0.9,20` là chữ bay từ góc phải về, `in=fall,...` thì
vừa bay vừa chao. Ghi `out=fall` mà không có `to` thì chữ rơi hẳn xuống sau taskbar.

**Khi nào hiện:** `show=always`, `singing` (đang hát), `break` (đoạn nghỉ giữa bài), `start` (trước câu đầu tiên, hợp
làm bảng tên bài), `paused` (đang tạm dừng).

## Ảnh, SVG, Lottie: `//! layer:`

Để file trong thư mục **cùng tên với kiểu lời**, nằm cạnh file `.hlsl`: `meo-hat.hlsl` thì ảnh nằm trong `meo-hat\`.

`//! layer: meo.lottie front x=0.9 y=30 size=60`

Mọi khóa của [layer trong skin](skins.md) đều dùng được (`x`, `y`, `size`, `flip`, `opacity`, `blend`, `speed`, `across`,
`bob`, `sway`, `beat`, `clock`, `paused`, `follow=progress`). Riêng `y` không ghi thì nằm giữa sân khấu, `size` không ghi thì cao 48.
Kiểu lời có thêm:

| Khóa | Ý nghĩa |
|---|---|
| `follow=word` | đứng trên chữ đang hát và nhảy sang chữ kế tiếp đúng nhịp. `x` là lệch ngang, `y` là cao hơn đầu chữ bao nhiêu (0 là chạm chữ), `hop=16` là nhảy cao bao nhiêu |
| `follow=sung` | chạy đều theo mép phần đã hát |
| `restart=line`, `restart=word` | hoạt hình chạy lại từ đầu mỗi câu, mỗi chữ |
| `loop=no` | chạy một lần rồi đứng ở khung cuối |
| `show=...` | khi nào hiện, như ở chữ |
| `hug=line` | ôm vừa câu đang hát: làm bong bóng, mảnh giấy, bảng gỗ sau chữ. `hug=next`, `hug=word` cũng được |
| `pad=18,10` | chừa quanh chữ, ngang và dọc (không ghi thì là 18,10) |
| `slice=20,20,20,20` | giữ nguyên bốn góc khi kéo giãn (trái, trên, phải, dưới, tính theo cỡ gốc của hình). Ảnh, SVG, Lottie đều được |

`back` nằm sau phần shader vẽ, `front` nằm trước (mặc định). Chữ và ảnh cùng phía thì dòng ghi sau nằm trên.

Tối đa 8 layer. Tên file chỉ dùng chữ không dấu, số, `-`, `_`, `.`, không có dấu cách. Gửi lên kho: tối đa 8 file kể cả font, mỗi file 8 MB, tổng 16 MB. Nhận `.json`, `.lottie`, `.svg`,
`.png`, `.jpg`, `.webp`, `.gif`, và font `.ttf`, `.otf`. Chỉ dùng hình và font mà bạn được phép chia sẻ lại; font tự
do (giấy phép OFL) trên Google Fonts là chắc ăn nhất.

## Shader

Thêm hàm `main` là có shader, viết y như [skin](skins.md): `time`, `level`, `beat`, `spectrum()`, `wave()`, `progress`,
`playing`, `colorA/B/C`, `paint()`, `rise()`, `daytime()`, và `//! feedback`, `//! cover`, `//! bloom` đều có.
Khác ở chỗ `uv` phủ hết sân khấu và `size` là cỡ sân khấu.

Thêm cho kiểu lời:

| Tên | Ý nghĩa |
|---|---|
| `lyrics(uv)` | hình các dòng chữ khai báo `shader` (màu đã nhân alpha). Chữ đó MusicBar không tự vẽ nữa, shader vẽ |
| `glyph(uv)` | ký tự nằm ở điểm này: `.x` vị trí trong câu 0 đến 1, `.y` số ngẫu nhiên riêng của ký tự, `.z` đã hát bao nhiêu 0 đến 1, `.w` là 1 trong ô ký tự và 0 ở ngoài |
| `lineBox()` | khung của câu đang hát: `float4(trái, trên, phải, dưới)` theo `uv` |
| `wordBox()` | khung của chữ đang hát |
| `sungX()` | mép phần đã hát, theo `uv.x` |
| `lineAge()`, `lineLeft()` | giây từ lúc câu bắt đầu, giây còn lại |
| `lineProgress()` | câu đã hát bao nhiêu, 0 đến 1 |
| `wordAge()` | giây từ lúc chữ đang hát bắt đầu |
| `lineIndex()`, `wordIndex()` | số thứ tự câu và chữ, hợp làm số ngẫu nhiên cho mỗi câu |
| `singing()` | 1 khi đang hát, 0 khi nghỉ, đổi mượt |
| `textBox(i)` | khung của dòng `//! text:` thứ i trong file (đếm từ 0), như `lineBox()` nhưng cho mọi dòng: câu trước, câu sau, tên bài... |
| `textShown(i)` | dòng đó có đang hiện không |
| `textLine(i)` | nó đang hiện câu thứ mấy của bài, -1 nếu không phải lời hoặc không có câu nào |
| `textAge(i)`, `textLeft(i)` | giây từ lúc nó hiện lên, giây còn lại |
| `textSince(i)` | giây từ lúc câu của nó bắt đầu được hát; âm là chưa tới, hợp để đếm ngược tới câu sau |
| `textLetters(i)` | dòng đó có bao nhiêu ký tự (không tính dấu cách). Cần bản 2.3 |
| `letterBox(i, n)` | khung của ký tự thứ n (từ 0) trong dòng thứ i, lúc nó đứng đúng chỗ, theo `uv`: đặt con trỏ gõ chữ, gạch chân từng chữ. Cần bản 2.3 |

Ví dụ chữ bốc lửa. Hai dòng chữ nằm chồng khít lên nhau: dòng `shader` đưa cho code làm củi (không hiện ra), dòng còn
lại là chữ người ta đọc, nằm trước ngọn lửa. Chữ có viền sẫm nên nền trắng hay đen đều rõ.

```hlsl
//! name: Lửa nhỏ
//! kind: lyrics
//! stage: 1000x120 center
//! text: line shader y=32 size=40 font=Montserrat weight=700 color=white shadow=none
//! text: line y=32 size=40 font=Montserrat weight=700 color=white sung=#FFF3B0>#FF8A1E sing=fill outline=3,#1C0905

float dots(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
float noise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3 - 2 * f);
    return lerp(lerp(dots(i), dots(i + float2(1, 0)), f.x), lerp(dots(i + float2(0, 1)), dots(i + 1), f.x), f.y);
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 at = uv * size;
    float heat = 0;
    // Nhìn xuống dưới xem có chữ đã hát không: càng xa chữ thì lửa càng yếu.
    for (int i = 1; i <= 30; i++)
    {
        float up = i * 1.4;
        float bend = (noise(float2(at.x * 0.06, at.y * 0.05 + time * 3)) - 0.5) * up * 0.8;
        float2 below = uv + float2(bend, up) / size;
        heat = max(heat, lyrics(below).a * glyph(below).z * (1 - i / 31.0));
    }
    // Chỗ cao chỗ thấp thì mới ra lưỡi lửa.
    heat = saturate(heat * (1.15 + 0.4 * beat) - 0.75 * noise(float2(at.x * 0.09, at.y * 0.035 + time * 2.4)));
    float3 fire = lerp(float3(0.85, 0.12, 0.02), float3(1, 0.8, 0.3), smoothstep(0.1, 0.6, heat));
    return paint(fire, smoothstep(0.02, 0.25, heat));
}
```

## Điều khiển từng chữ: `letter()`

Những khóa ở trên là đồ có sẵn cho nhanh. Muốn khác hẳn thì ghi thêm `move` vào dòng chữ rồi viết hàm này, MusicBar gọi
nó cho **từng ký tự, mỗi khung hình một lần**, bạn bảo ký tự đó đứng đâu thì nó đứng đó:

```hlsl
//! name: Đu quay
//! kind: lyrics
//! stage: 900x150 center
//! text: line move y=34 size=34 font=Lexend weight=700 color=white sung=#FFD166 outline=2.5,#101322 in=none

void letter(inout Letter l)
{
    // Chưa hát thì bay vòng quanh giữa sân khấu.
    float a = l.index / l.count * 6.283 + time * 1.6;
    float2 ring = float2(size.x * 0.5 + cos(a) * 330, size.y * 0.45 + sin(a) * 42);

    // Tới lượt thì sà về chỗ của mình, chạm đúng lúc được hát.
    float land = smoothstep(-0.7, 0, l.since);
    l.pos = lerp(ring, l.home, land);
    l.scale = lerp(0.65 + 0.35 * sin(a), 1, land);
    l.angle = lerp(cos(a) * 25, 0, land);
    l.depth = lerp(sin(a), 1, land);
    l.color.a = saturate(l.age * 3);
}
```

**Bạn ghi vào:**

| Tên | Ý nghĩa | Không ghi thì |
|---|---|---|
| `l.pos` | tâm của ký tự, pixel, tính từ góc trên bên trái sân khấu (`size` là cỡ sân khấu) | ở chỗ của nó trong câu |
| `l.scale` | to nhỏ, ngang và dọc riêng: `float2(1, 0.2)` là bẹp dí, số âm là lật ngược | 1 |
| `l.angle` | xoay, độ | 0 |
| `l.color` | nhân với màu của chữ: `.rgb` để nhuộm, `.a` để mờ đi | 1 |
| `l.depth` | gần hay xa: số lớn đè lên số nhỏ; **số âm thì nằm sau** hình vẽ của `main()` và các layer `front` | 0 |
| `l.memory` | bốn con số của riêng ký tự này, khung hình sau đọc lại được: tốc độ, độ cao, đã chạm đất chưa... Lúc đầu là 0, tua bài thì về 0 | giữ nguyên |

**Bạn đọc được:**

| Tên | Ý nghĩa |
|---|---|
| `l.home` | chỗ của ký tự trong câu, nơi nó nên đứng để người ta đọc được |
| `l.box` | bề ngang và chiều cao ký tự, pixel |
| `l.since` | giây tính từ lúc ký tự này được hát: âm là chưa tới, -0.5 là còn nửa giây |
| `l.length` | ký tự này hát trong bao nhiêu giây |
| `l.sung` | đã hát bao nhiêu, 0 đến 1 |
| `l.age` | giây từ lúc câu hiện lên (âm nếu dùng `hang` để câu có mặt sớm) |
| `l.left` | giây còn lại của câu (âm nếu dùng `stay` để câu nán lại) |
| `l.index`, `l.count` | ký tự thứ mấy (từ 0), câu có bao nhiêu ký tự |
| `l.word`, `l.words` | thuộc chữ thứ mấy, câu có bao nhiêu chữ |
| `l.lineNumber` | câu thứ mấy trong bài |
| `l.text` | dòng `//! text:` thứ mấy trong file (từ 0), khi nhiều dòng cùng ghi `move` |
| `l.random` | số ngẫu nhiên 0 đến 1 của riêng ký tự, không đổi theo thời gian |

Dùng được cả `time`, `beat`, `level`, `spectrum()`, `wave()`, `progress`, `playing`, `colorA/B/C`, `frameDelta()`, `daytime()`,
`lineBox()`, `wordBox()`, `textBox(i)` cùng họ hàng của nó, `letterBox(i, n)`, `barBox()`, và mọi hàm bạn tự viết chung với `main`. Không đọc được `cover()`, `previous()`, `lyrics()`, `glyph()`.
Màu lúc hát, `hang`, `stay`, `wave`, `pop`, `in`, `out` vẫn chạy bình thường, cộng thêm lên trên; muốn tự lo hết thì ghi `in=none out=none`.

Cần vật lý thật thì dùng `l.memory`. Chữ rơi, nảy mấy cái rồi nằm yên:

```hlsl
//! name: Chữ nảy
//! kind: lyrics
//! stage: 900x150 center
//! text: line move y=22 size=34 font=Lexend weight=700 color=white sung=#7CF5C4 outline=2.5,#101322 in=none

void letter(inout Letter l)
{
    // memory: x là đang cao bao nhiêu, y là tốc độ, z là đã buông tay chưa.
    if (l.memory.z < 0.5) l.memory = float4(170, 0, 0, 0);
    if (l.since > -0.35) l.memory.z = 1;
    if (l.memory.z > 0.5)
    {
        float dt = min(frameDelta(), 0.033);
        l.memory.y -= 1500 * dt;
        l.memory.x += l.memory.y * dt;
        if (l.memory.x < 0) l.memory.xy = float2(0, abs(l.memory.y) < 60 ? 0 : -l.memory.y * 0.45);
    }
    l.pos.y = l.home.y - l.memory.x;
    l.angle = l.memory.x * (l.random - 0.5) * 0.8;
}
```

Muốn mấy câu sắp xếp theo nhau thì hỏi `textBox(i)`. Hai câu gần nhất nằm so le, câu bên trái câu bên phải như nhắn tin:

```hlsl
//! name: So le
//! kind: lyrics
//! stage: 700x100 center
//! text: line move y=24 size=24 color=#FFFFFF90 sung=white sing=word outline=2,#101322 stay=next in=none out=none
//! text: prev move y=66 size=24 color=#FFFFFFB0 outline=2,#101322 in=none out=none

void letter(inout Letter l)
{
    int i = (int)(l.text + 0.5);
    float4 b = textBox(i) * size.xyxy;
    // Câu chẵn dạt về mép trái, câu lẻ dạt về mép phải.
    bool right = fmod(l.lineNumber, 2) > 0.5;
    l.pos.x += right ? size.x - 10 - b.z : 10 - b.x;
    // Vừa bị câu mới đẩy lên thì trượt từ chỗ cũ (thấp hơn 42 pixel) lên chỗ mới.
    if (i == 1) l.pos.y += 42 * exp(-l.age * 10);
    l.color.a = i == 0 ? saturate(l.age * 6) : 1;
}
```

Vài điều nên biết:

- `main()` vẫn vẽ song song: vẽ hành tinh ở `main`, cho chữ lượn quanh nó ở `letter()`. Hai hàm nằm chung file nên dùng
  chung hằng số và hàm phụ. Xem mẫu **Vành đai lời ca**.
- `glyph(uv)` trong `main` đi theo ký tự tới tận nơi nó đang đứng, nên chữ vừa bay vừa cháy cũng được.
- Tối đa 256 ký tự mỗi dòng. Vòng lặp phải có số lần cố định (`for`), không dùng `while` hay `do`.
- `letter()` chạy được cả trên máy không có card đồ họa.
- Câu hát xong là người ta liếc xuống đọc: cho chữ về `l.home` lúc `l.since` gần 0, trước đó muốn quậy gì thì quậy.

## Máy yếu, máy không có card

Kiểu có shader cần card đồ họa chạy được Direct3D 11 (gần như máy nào cũng có). Máy không có thì chữ và layer vẫn hiện,
chỉ thiếu phần shader.

## Làm cho đẹp

- Người ta nhìn liếc rồi quay lại làm việc: **đọc được chữ trước**, hiệu ứng tính sau.
- Màn hình nền nào cũng có thể nằm phía sau, trắng tinh hay đen sì. Cho chữ một viền hoặc bóng để nền nào cũng rõ.
- Tiếng Việt nhiều dấu trên đầu chữ: chừa chỗ, và thử với câu có "Ế", "Ỗ", "Ự".
- Thử câu rất dài và câu một chữ.
- Chừa mép: đồ vẽ sát mép sân khấu sẽ bị cắt ngang.

## Gửi lên kho

Cài đặt → Kho giao diện → **Chia sẻ**, chọn kiểu lời của bạn. MusicBar tự quay đoạn xem trước với một bài hát mẫu, gửi
kèm ảnh, Lottie và font. Bạn đăng nhập Google trên trang web rồi bấm Gửi duyệt là xong. Gửi thẳng từ
[musicbar.truclv.com](https://musicbar.truclv.com) cũng được.

## Nhờ AI viết kiểu lời

Dán đoạn này cho AI (ChatGPT, Claude, Gemini...), thay phần trong ngoặc vuông:

```
Viết giúp tôi một kiểu lời cho MusicBar: [tả kiểu bạn muốn, ví dụ: chữ phấn trên bảng đen, hát tới đâu viết tới đó,
góc phải có con mèo gật gù theo nhạc].

Đọc kỹ định dạng ở https://musicbar.truclv.com/guide/lyrics.md?lang=vi và làm đúng theo đó:
- Một file .hlsl, các dòng //! nằm trong 40 dòng đầu, có //! kind: lyrics.
- Ưu tiên khai báo bằng //! text: và //! layer:. Muốn từng ký tự bay nhảy theo ý mình thì ghi move và viết hàm letter();
  viết hàm main khi cần vẽ thứ mà khai báo không làm được.
- Chữ phải đọc được trên cả nền trắng lẫn nền đen (có viền hoặc bóng), chừa chỗ cho dấu tiếng Việt.
- Vòng lặp có số lần cố định, tối đa 32, không dùng while. Không khai báo texture hay sampler, không #include.
- Nếu dùng ảnh, SVG hay Lottie thì nói rõ tên file và để trong thư mục cùng tên với file .hlsl. SVG thì viết luôn cho tôi.
```

Nhập vào mà MusicBar báo lỗi thì bấm **Copy lỗi** rồi dán lại cho AI sửa.
