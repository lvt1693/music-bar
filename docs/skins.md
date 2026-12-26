# Tự làm skin cho MusicBar

> **Bản mới, có hình chạy thật cho từng ví dụ:** [https://musicbar.truclv.com/guide/skins](https://musicbar.truclv.com/guide/skins) (tiếng Việt và English).

Skin là một file `.hlsl` nhỏ: một **pixel shader** vẽ thanh dưới taskbar bằng card đồ họa, giống
Shadertoy. MusicBar đưa vào cho skin thời gian, vị trí bài đang phát, độ to, nhịp, phổ âm, dạng sóng
và ba màu. Skin chỉ việc trả về màu cho từng điểm ảnh.

Skin chỉ vẽ được, không đọc file và không vào mạng, nên nhận skin của người khác cũng an toàn.

**Cài skin:** Cài đặt → Thanh tiến trình → Skin của bạn → **Nhập skin…**, chọn file `.hlsl`.
Skin hiện ngay trong thư viện với bản xem trước chạy thật. Nếu file có lỗi, MusicBar báo đúng dòng lỗi.
Bấm **Thêm skin mẫu** để có 4 skin làm sẵn (Liquid Chrome, Comet, Plasma, Synthwave) mà xem và sửa.

> Nhờ AI làm skin? Kéo xuống mục [Nhờ AI viết skin](#nhờ-ai-viết-skin): có sẵn câu lệnh để dán.

---

## Một skin trông như thế nào

```hlsl
//! name: Neon Fill
//! author: Tên bạn
//! kind: progress
//! description: Dải neon tô tới chỗ đang phát

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float played = step(uv.x, progress);              // 1 ở phần đã phát
    float glow = exp(-rise(uv) * 4.0) * (0.6 + 0.4 * level);
    float3 color = lerp(colorB.rgb, colorA.rgb, uv.x);
    return paint(color, played * glow);
}
```

- Mấy dòng `//!` ở đầu là phần giới thiệu skin:
  - `name`: tên hiện trong thư viện.
  - `author`: tác giả.
  - `kind`: skin thuộc loại nào, quyết định nó nằm ở tab nào trong Cài đặt → Thanh tiến trình:
    - `progress`: thanh tiến trình (cũng là mặc định khi không ghi kind).
    - `visualizer`: nhảy theo nhạc.
    - `led`: dải LED RGB (nằm chung tab với các dải LED có sẵn).
    - `skin`: **đồ trang trí** (từ 2.0.4), làm ra để đẹp cả khi không có nhạc. Xem
      [Skin trang trí](#skin-trang-trí-kind-skin).
    - `lyrics`: kiểu lời bài hát phía trên taskbar, có cách khai báo riêng, xem [Tự làm kiểu lời](lyrics.md).
  - `description`: một câu mô tả.
- Hàm `main` chạy cho **từng điểm ảnh** và trả về màu của điểm đó.
- MusicBar tự thêm phần khai báo đầu vào ở trên file, bạn không cần viết lại.

## Đầu vào

| Tên | Kiểu | Ý nghĩa |
|---|---|---|
| `uv` | `float2` | Vị trí điểm ảnh, 0 đến 1. `uv.x` chạy dọc taskbar từ trái sang phải (taskbar dọc: từ dưới lên). `uv.y` từ mép trên xuống mép dưới của thanh. |
| `size` | `float2` | Kích thước thanh, đơn vị pixel (thường khoảng 1920 × 32 đến 48). Dùng `uv * size` khi cần đơn vị pixel. |
| `time` | `float` | Giây, tăng đều. Khi tạm dừng nhạc nó chạy chậm lại, nên skin vẫn trôi nhẹ. |
| `progress` | `float` | Đã phát bao nhiêu của bài, 0 đến 1 (0 nếu trình phát không báo). |
| `level` | `float` | Độ to lúc này, 0 đến 1, đã tự cân theo bài (nhạc nhỏ vẫn nhảy). |
| `beat` | `float` | 1 ngay lúc có nhịp mạnh (trống, bass), giảm về 0 trong khoảng 0,25 giây. |
| `playing` | `float` | 1 khi đang phát, 0 khi tạm dừng. |
| `colorA`, `colorB`, `colorC` | `float4` | Ba màu của bảng màu: màu chính, màu phụ, màu nhấn. Lấy theo bài hát, hoặc bảng màu người dùng chọn cho skin. Dùng `.rgb`. |
| `bottomEdge` | `float` | 1 khi mép màn hình ở dưới thanh (taskbar nằm dưới), 0 khi ở trên. Thường chỉ cần `rise(uv)`. |

## Hàm có sẵn

| Hàm | Trả về |
|---|---|
| `spectrum(x)` | Phổ âm tại `x` (0 là trầm nhất, 1 là bổng nhất), giá trị 0 đến 1. |
| `wave(x)` | Dạng sóng tại `x` (0 đến 1 dọc khoảng 15 ms âm thanh gần nhất), giá trị −1 đến 1, đã chỉnh cho đủ cao. |
| `rise(uv)` | Khoảng cách từ mép màn hình, 0 đến 1: 0 sát mép màn hình, 1 ở phía màn hình nền. Dùng để thứ gì đó "mọc lên" từ mép. |
| `paint(rgb, alpha)` | Màu trả về đúng cách (alpha nhân sẵn). **Luôn trả về bằng `paint`.** |

Ngoài ra dùng được mọi hàm của HLSL: `sin`, `cos`, `frac`, `floor`, `abs`, `pow`, `exp`, `length`,
`dot`, `lerp`, `smoothstep`, `step`, `saturate`, `clamp`, `min`, `max`…

## Quy tắc

1. Chỉ một hàm vào là `float4 main(float2 uv : TEXCOORD) : COLOR`. Được viết thêm hàm phụ ở trên nó.
2. Trả về bằng `paint(màu, độ_đậm)`. Chỗ nào không vẽ thì trả `paint(0, 0)` hoặc độ đậm 0.
3. Shader được dịch theo chuẩn `ps_3_0`. Vòng lặp nên dưới khoảng 64 lần, và phải có số lần cố định.
   Chuẩn này có trần: khoảng 210 hằng số, 32 thanh ghi tạm, và card đồ họa từ chối shader quá khoảng
   3.000 lệnh. Skin vượt trần (hay dùng thứ `ps_3_0` không có, như mảng đọc theo chỉ số tính lúc chạy)
   được MusicBar tự dịch theo shader model 5 và vẽ bằng Direct3D 11 (Cài đặt → Chung → Bộ vẽ skin: Tự
   động). Skin muốn ai cũng chạy được (máy không có Direct3D 11, người chọn Chỉ cách cũ, bản cũ) thì vẫn
   nên giữ trong trần `ps_3_0`.
4. Không đặt tên biến trùng từ khóa của HLSL: `line`, `point`, `triangle`, `sample`, `texture`,
   `vector`, `matrix`, `half`, `in`, `out`, `inline`, `string`.
5. Không dùng `#include`, texture riêng hay biến toàn cục có giá trị khởi tạo (ngoài `const`).
6. Phần chữ lyrics nằm trên thanh: MusicBar tự làm mờ skin dưới chữ, nhưng skin nên để chừa nhiều
   chỗ tối hoặc trong suốt. Một dải màu đặc kín cả thanh sẽ khó nhìn.
7. Kiểu `progress` nên thể hiện được `progress`. Kiểu `visualizer` thì không bắt buộc.

## Skin trang trí (kind: skin)

Từ MusicBar 2.0.4, `//! kind: skin` là đồ trang trí cho taskbar: một con mèo nằm ngủ, mái hiên phủ tuyết, bể cá.
Nó khác các loại kia ở chỗ không cần nhạc:

- **Không có nhạc vẫn hiện**, kể cả khi bật "Ẩn khi không có nhạc".
- **`time` chạy đủ tốc độ** khi không phát nhạc (các loại khác chạy chậm lại hoặc đứng yên), và thanh vẽ khoảng
  32 khung một giây thay vì 4.
- Nằm ở tab **Skin** trong Cài đặt và trong Kho giao diện. Kho chỉ cho bản 2.0.4 trở lên thấy loại này.

Khi không có nhạc, skin nhận `playing` = 0, `progress` = 0, `level` khoảng 0,16 (nhịp thở chậm), `beat` gần 0,
`spectrum()` khoảng 0,1 đến 0,2. Cảnh phải đẹp và sống động ngay trong trạng thái đó: đó là lúc người ta nhìn nó
nhiều nhất. Nhạc chỉ là gia vị (đèn nháy theo phổ, bong bóng theo nhịp), đừng để cả khung nhảy theo nhạc. Skin nằm
trên màn hình cả ngày, nên chuyển động êm, vòng lặp không lộ chỗ nối, không nháy nhanh, và nhẹ máy (nó chạy cả lúc
không có nhạc).

## Vẽ tràn lên trên taskbar (headroom)

Skin có thể xin thêm một khoảng phía trên taskbar (lửa bốc lên, tia lửa bay, một thanh kiếm nằm trên mép taskbar)
bằng một dòng ở đầu file:

```hlsl
//! headroom: 160
```

- Số là chiều cao xin thêm, đơn vị DIP như `size`, tối đa 200. Taskbar nằm ngang mới có (trên hoặc dưới màn hình).
- Vùng này trong suốt và chuột bấm xuyên qua. MusicBar chỉ hiện nó khi phía đó **chỉ có màn hình nền**: có cửa sổ,
  menu Start, thông báo hay game ở đó thì nó tự ẩn, skin chỉ còn trên thanh. Người dùng bật **Cho skin vẽ tràn lên
  trên cửa sổ** (Cài đặt → Thanh tiến trình → Skin) thì nó vẽ cả lên cửa sổ app, chỉ còn ẩn khi có app toàn màn
  hình, game, menu Start, thông báo hay menu chuột phải.
- `uv` vẫn đo theo thanh: trong vùng headroom `rise(uv)` lớn hơn 1. Độ cao tính bằng pixel từ mép màn hình là
  `rise(uv) * size.y`, đi từ 0 đến `size.y` trên thanh rồi tiếp lên trên.
- `headroom()` cho biết khoảng đang hiện (cùng đơn vị với `size`), **0 khi bị ẩn**, và cũng là 0 trong các ô xem
  trước. Skin nên tự xếp lại khi nó bằng 0 (ví dụ thu hình vào trong thanh), để lúc nào cũng đẹp.
- Skin có headroom dùng trục x của màn hình: thanh bị cắt quanh các icon chứ không bị dồn lại, nên phần trên và phần
  dưới luôn khớp nhau.
- Vùng headroom không có nền: chỗ nào không vẽ thì trả độ đậm 0 để màn hình nền lộ ra. Ánh sáng (lửa, quầng) nên
  lấy độ đậm theo độ sáng, ví dụ `a = max(c.r, max(c.g, c.b)); return paint(c / max(a, 1e-3), a);`.
- `main` phải đúng dạng `float4 main(float2 uv : TEXCOORD) : COLOR`, vì MusicBar bọc nó để đo `uv` theo thanh. Skin
  quá lớn cho WPF (ps_3_0 hết thanh ghi) sẽ tự chạy bằng Direct3D 11 khi để chế độ Tự động.

## Engine 2.0: khung trước, bìa đĩa, bloom

Ba thứ mới, xin bằng dòng `//!` ở đầu file. Chúng chỉ có trên Direct3D 11 (chế độ Tự động tự chọn); trên WPF các hàm
vẫn có nhưng trả giá trị thay thế, nên skin vẫn dịch được.

```hlsl
//! feedback          skin đọc lại khung trước của chính nó
//! feedback: state   hai lượt mỗi khung: lượt trạng thái, rồi lượt vẽ hình
//! cover             bìa đĩa bài đang phát thành ảnh để đọc
//! bloom: 0.5 0.8    quầng sáng nhiều lượt quanh chỗ sáng: độ mạnh, ngưỡng sáng
```

- `previous(uv)`: màu khung trước (hoặc trạng thái đã giữ) tại `uv` của skin, đo theo thanh như `uv`. Khung đầu và
  khi sang bài mới là `float4(0, 0, 0, 0)`: dùng `a < 0.5` để biết phải dựng lại từ đầu.
- `statePass()`: với `feedback: state`, đúng trong lượt trạng thái. Lượt này đọc trạng thái cũ bằng `previous` và
  trả về trạng thái mới (giữ dạng số thực 16 bit, không bị kẹp 0 đến 1). Lượt sau (`statePass()` sai) đọc trạng thái
  vừa làm bằng `previous` và vẽ hình. Dùng cho thứ cần nhớ lâu: màu loang, cát chảy, vết tích.
- `frameDelta()`: số giây từ khung trước (chậm lại khi tạm dừng, như `time`). Dùng để mờ dần đều tay:
  `last * exp(-frameDelta() * 3)`.
- `cover(p)`, `coverBlur(p, lod)`: màu bìa đĩa tại `p` (0 đến 1 trên bìa); `lod` càng lớn càng nhòe (0 nét, 9 là màu
  trung bình cả bìa). `hasCover()` cho biết có bìa không (không có thì hai hàm trả dải màu `colorB` sang `colorA`),
  `coverAspect()` là rộng chia cao.
- Bloom chạy sau skin, trên cả phần phía trên taskbar: hình được giữ ở dạng số thực nên chỗ sáng hơn 1 vẫn tỏa quầng.
- Đọc `previous` lệch ra một điểm ảnh mỗi khung là cách làm chất lỏng, vệt sáng, khói đọng. Đọc lại nhiều lần thì
  hình nhòe dần: lọc Catmull-Rom rồi kẹp trong 4 điểm ảnh gần nhất giữ nét được hàng phút.

### Giờ thật trong ngày (từ 2.0.4)

`//! daytime` cho skin biết đồng hồ của máy, để cảnh đi theo một ngày thật: sáng hồng, trưa trong, hoàng hôn lúc
chiều xuống, lên đèn khi tối. Mọi skin dùng engine 2.0 đều có, dòng này xin engine khi skin không dùng gì khác.

- `daytime()`: giờ trong ngày, 0 đến 24, có phần lẻ (14,5 là 14 giờ 30).
- `yearday()`: ngày thứ mấy trong năm, 1 đến 366. `weekend()`: đúng vào thứ Bảy, Chủ nhật.
- Có các hàm này thì `MUSICBAR_DAYTIME` được định nghĩa. Bản cũ hơn và WPF không có đồng hồ: dùng `#ifdef` để chọn
  một giờ đẹp thay thế, skin vẫn chạy được ở đó.

```hlsl
float hourNow()
{
#ifdef MUSICBAR_DAYTIME
    return daytime();
#else
    return 16.5;   // bản cũ: giờ đẹp nhất của cảnh
#endif
}
```

Hoàng hôn thật kéo dài cả tiếng: chuyển màu êm theo từng phút, đừng nhảy cảnh. Chuyển động của skin vẫn theo `time`,
đồng hồ chỉ đổi ánh sáng và màu.

## Layer: Lottie, SVG, ảnh

Skin có thể kèm hình vẽ sẵn, đặt trước hoặc sau phần shader vẽ. Mỗi layer một dòng `//! layer:` (tối đa 8, trong 40
dòng đầu); dòng trên nằm dưới, dòng dưới đè lên. File đặt trong thư mục mang tên skin, cạnh nó:
`Skins\may-bay-giay.hlsl` và `Skins\may-bay-giay\plane.lottie`. Layer chỉ có trên Direct3D 11 (Tự động tự chọn).

```hlsl
//! headroom: 130
//! layer: plane.lottie back y=56 size=104 flip=x across=30 bob=5,3.1 sway=2,4.3
//! layer: sparkle.svg front x=0.8 y=-10 size=20 blend=add beat=0.2
```

- **Loại file:** Lottie (`.json`, `.lottie`, cả ảnh bên trong), SVG tĩnh hoặc động bằng SMIL (`animate`,
  `animateTransform`...; animation bằng CSS thì không chạy), ảnh `.png .jpg .webp .bmp`, ảnh động `.gif .webp`.
  Biểu thức (expression) trong Lottie không chạy. Mỗi file tối đa 32 MB.
- **`front` / `back`:** đè lên hình của shader (mặc định) hay nằm sau nó: layer sau chỉ lộ ra chỗ shader trong suốt,
  nên vật của skin che được nó (máy bay giấy lượn sau đám mây).
- **Vị trí, tính bằng DIP:** `x` là tâm theo bề ngang thanh (0 mép trái, 1 mép phải, mặc định 0,5); `y` là tâm cách
  mép taskbar phía desktop bao xa, dương là lên vùng headroom, âm là xuống trong thanh (mặc định giữa thanh); `size`
  là chiều cao (mặc định bằng thanh), bề ngang theo tỉ lệ của hình.
- **Hình dạng:** `flip=x|y|xy` lật, `opacity=0..1`, `blend=normal|add|screen|multiply|overlay|lighten|darken`.
- **Chuyển động:** `speed` (tốc độ phát, mặc định 1), `across=giây` (bay hết bề ngang thanh trong ngần ấy giây, trái
  sang phải; số âm là phải sang trái; `x` thành chỗ bắt đầu), `bob=độ_cao,giây` (nhấp nhô), `sway=độ,giây` (lắc),
  `beat=0.1` (phồng theo nhịp).
- **Đồng hồ:** `clock=music` (mặc định: theo đồng hồ của skin, chậm lại khi tạm dừng) hay `clock=always`;
  `paused=hide` cho layer mờ đi khi nhạc dừng.
- **Làm thanh tiến độ:** `follow=progress` cho layer đi theo bài, từ mép trái lúc đầu bài tới mép phải lúc hết bài
  (bỏ qua `x` và `across`); tua thì nó lướt tới, sang bài mới thì về đầu thanh.
- **Shader đọc layer:** `layerBack(uv)` và `layerFront(uv)` trả màu (nhân sẵn alpha) của layer tại `uv` của skin, đo như
  `uv`. Dùng để đổ bóng của layer lên cảnh, làm phản chiếu, hay quầng sáng quanh nó.
- Layer vẽ bằng Skia trên CPU mỗi khung một lần cho cả thanh lẫn headroom: một Lottie vài trăm hình mất dưới 1 ms.
  Skin có layer trên kho (như Girl on Cloud) được MusicBar 2.0.2 trở lên tải kèm file của nó, kiểm tra SHA-256 từng
  file.
- **Gửi skin có layer lên kho:** từ app (2.0.3 trở lên) thì nút Chia sẻ tự gửi kèm các file mà dòng `//! layer` gọi
  tới, lấy trong thư mục của skin; trên web thì chọn thêm chúng ở ô *File hình động của skin*. Tên file phải đúng như
  trong dòng `//! layer` (chữ hoa thường không sao). Thiếu file nào là kho không nhận, file thừa bị bỏ ra. Mỗi file
  qua máy quét: Lottie phải là Lottie thật, `.lottie` chỉ chứa animation và ảnh, SVG không có script, handler hay
  link ra ngoài, ảnh kiểm theo phần đầu file. Tối đa 8 file, mỗi file 8 MB, tổng 16 MB.

## Mẹo cho đẹp

- Mọc từ mép màn hình: dùng `rise(uv)` làm "độ cao".
- Đối xứng như các visualizer của MusicBar (trầm ở giữa, bổng ra hai đầu): `spectrum(abs(uv.x - 0.5) * 2)`.
- Nhịp: cho độ sáng hoặc kích thước nhân thêm `(1 + 0.3 * beat)`.
- Chuyển màu mượt: `lerp(colorB.rgb, colorA.rgb, t)`, rồi điểm `colorC` ở chỗ sáng nhất.
- Phát sáng: `exp(-khoảng_cách / bán_kính)` cho quầng sáng mềm.
- Đơn vị pixel giúp hình không bị kéo giãn: `float2 px = uv * size;`.
- Skin có nền (mặt nước, kim loại, hồ...) nên **phủ kín cả thanh**, từ mép này sang mép kia, góc vuông. Đừng vẽ khung
  bo góc hay chừa viền: thanh đã nằm sẵn trên taskbar, khung thừa trông như một miếng dán.
- Ảnh mẫu (ảnh AI, ảnh minh họa) thường vẽ cả một trình phát nhạc: chỉ lấy phần thanh, bỏ khung, nút, chữ, bìa đĩa.
- Vật chính (con cá, con thuyền, thanh kiếm) phải có khối: sáng tối theo mặt, viền sáng phía có đèn, bóng mờ ở chỗ hai
  lớp chồng nhau. Mảng màu phẳng chồng lên nhau trông như giấy cắt dán.
- Quầng sáng cộng **quanh** vật, không cộng đè lên vật (không thì giữa vật cháy trắng).
- Taskbar chỉ cao 32 đến 48 điểm ảnh: chi tiết nhỏ hơn khoảng 2 điểm ảnh sẽ nhấp nháy, bỏ đi hoặc làm mờ dần theo cỡ.
- Thứ chuyển động nên trôi theo một nhịp đều (ví dụ `x - time * tốc_độ`); thay hình dạng theo phổ âm từng khung dễ
  bị giật. Nhịp nhạc hợp với sự kiện rời: một vòng sóng, một chùm tia lửa, một lần lóe.

## Ví dụ: visualizer cột đối xứng

```hlsl
//! name: Mirror Bars
//! kind: visualizer
//! description: Cột nhạc đối xứng, trầm ở giữa

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float columns = floor(size.x / 6.0);                  // mỗi cột rộng 6 px
    float column = floor(uv.x * columns) / columns;
    float inColumn = frac(uv.x * columns);
    float value = spectrum(abs(column - 0.5) * 2.0) * (1.0 + 0.25 * beat);
    float bar = step(rise(uv), value) * step(inColumn, 0.6);
    float3 color = lerp(colorB.rgb, colorA.rgb, rise(uv));
    return paint(color, bar * 0.9);
}
```

Muốn xem thêm, đọc 4 skin mẫu trong thư mục [`skins/`](../skins) của repo.

---

## Skin lớn (Direct3D 11)

Skin bình thường chạy theo chuẩn `ps_3_0` như ở trên. Skin nào vượt trần của chuẩn đó thì MusicBar tự dịch
nó theo **shader model 5** và vẽ bằng **Direct3D 11** (Cài đặt → Chung → Bộ vẽ skin: Tự động). Bạn không
phải khai báo gì: cùng file `.hlsl`, cùng đầu vào, cùng `main`, cùng `paint()`.

Với Direct3D 11 bạn có thêm:

- **Vòng lặp dài**: hàng trăm bước mỗi điểm ảnh. Đủ cho cảnh 3D thật bằng raymarching (bắn tia qua cảnh),
  mây thể tích, nước phản chiếu.
- **Số nguyên và phép bit**: `int`, `uint`, `<<`, `^`, `asuint()`. Dùng để làm hàm ngẫu nhiên ổn định.
- **Mảng** đọc và ghi theo chỉ số tính lúc chạy, và mảng hằng `static const float a[] = { ... };`.
- Không còn trần khoảng 210 hằng số, 32 thanh ghi và 3.000 lệnh.

Cần nhớ:

- Skin như vậy **chỉ chạy được trên máy có Direct3D 11**, với bản MusicBar có mục Bộ vẽ skin. Người chọn
  "Chỉ cách cũ (WPF)" hay dùng bản cũ sẽ thấy skin báo lỗi dịch. Nên ghi rõ "Needs Direct3D 11" trong
  `description`.
- **Nặng card đồ họa**: thanh 1920 × 48 điểm ảnh vẽ 30 lần mỗi giây là gần 3 triệu điểm ảnh mỗi giây. Một
  cảnh mây 3D 40 bước tốn khoảng 5% của một card RTX 2060; card tích hợp đời cũ chậm hơn chừng 15 lần.
- Hàm ngẫu nhiên kiểu `frac(sin(x) * 43758.5)` cho kết quả **khác nhau** giữa hai bộ vẽ (hàm `sin` tính
  khác nhau). Skin lớn nên dùng hàm băm số nguyên, máy nào cũng ra như nhau:

```hlsl
uint pcg(uint v)
{
    uint state = v * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

// Một số ngẫu nhiên từ 0 đến 1 cho mỗi ô lưới (ví dụ vị trí một ngôi sao).
float hash2(int2 p) { return pcg(asuint(p.x) + pcg(asuint(p.y))) * (1.0 / 4294967295.0); }
```

Muốn nhờ AI viết skin kiểu này thì thêm vào câu lệnh ở dưới: "skin lớn, dùng shader model 5 (Direct3D 11),
được dùng vòng lặp dài và số nguyên".

---

## Nhờ AI viết skin

Dán **toàn bộ file này** vào ChatGPT, Claude, Gemini…, kèm câu lệnh sau (sửa phần mô tả theo ý bạn):

```
Đây là tài liệu skin của MusicBar. Hãy viết cho tôi một skin MusicBar (một file .hlsl
đúng theo tài liệu) với mô tả: [mô tả của bạn, ví dụ: "những giọt mưa neon rơi xuống,
rơi nhanh hơn khi nhạc to, mỗi nhịp trống làm mặt nước gợn sóng"].
Kiểu: [progress, visualizer, led, hoặc skin nếu là đồ trang trí đẹp cả khi không có nhạc].
Yêu cầu: có đủ dòng //! name, kind, description; chỉ dùng các đầu vào và hàm trong tài liệu;
trả về bằng paint(); không đặt tên biến trùng từ khóa HLSL; chừa chỗ tối cho lyrics dễ đọc.
Chỉ trả về nội dung file .hlsl.
```

Lưu câu trả lời thành file `tên-skin.hlsl` rồi nhập vào MusicBar. Nếu MusicBar báo lỗi, dán
nguyên dòng lỗi lại cho AI và nhờ nó sửa.
