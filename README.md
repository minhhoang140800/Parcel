# Parcel 1.7.12 · Windows portable source build

Giao diện mới (WebView2, nhúng sẵn trong Parcel.exe): tab theo Chrome profile, rê chuột vào icon file để Pause/Resume/Retry/mở thư mục, Settings dạng panel trượt (đóng bằng ×, Esc hoặc bấm ra ngoài). Mỗi profile có thư mục tải riêng, đổi tên bằng biểu tượng bút, tắt Parcel cho profile bằng dấu ×. Cần Microsoft Edge WebView2 Runtime (có sẵn trên Windows 10/11).

Cập nhật: Parcel tự kiểm tra bản mới khi mở và mỗi 12 giờ, hiện dải "Update now". Bấm là tải bản nhẹ, kiểm SHA-256, thay file và tự mở lại; extension tự Reload. yt-dlp tự cập nhật mỗi tuần.

Cài trên máy mới: giải nén **Parcel-Setup.zip** (khoảng 115 KB), mở **Parcel.exe** và làm theo **HUONG DAN.txt**. Lần chạy đầu Parcel tự tải yt-dlp, Deno, FFmpeg (kiểm SHA-256) và tự kết nối Chrome nhờ ID extension cố định `npifhmnbgikofepebjognkedpbgijfbi`.

1. Giải nén vào thư mục cố định, ví dụ `C:\Tools\Parcel`.
2. Chạy **Build.cmd**. Script dùng trình biên dịch .NET Framework 4.x của Windows để tạo và mở **Parcel.exe** ngay tại thư mục này. Các lần sau mở **Parcel.exe**. Không cần admin.
3. Trong Chrome, mở `chrome://extensions` → **Developer mode** → **Load unpacked** → chọn thư mục **extension**. Copy **ID** của extension.
4. Trong Parcel, vào **Settings → Connect to Chrome**. Parcel tự dò ID của extension đã nạp từ thư mục **extension** (Chrome, Edge, Brave), bấm **OK**. Popup extension hiện **Connected** khi kết nối được. Để Parcel chạy trong khay hệ thống. Bạn có thể bật **Start with Windows** để tự chạy sau đăng nhập.
5. Trong popup extension, mục **Settings** cho đặt thư mục riêng theo profile (để trống thì dùng thư mục trong Settings của Parcel). Bật **Send file downloads to Parcel** để tự tiếp quản lượt tải GET có `Content-Disposition: attachment` hoặc kiểu file nhị phân (zip, exe, iso, video...). Menu chuột phải có **Download with Parcel** trên link và **Download video with Parcel** trên video. Cookie đăng nhập của Chrome được chuyển sang Parcel cho từng lượt tải (trừ YouTube); lượt tải POST vẫn nên tải qua Chrome.
6. Bản GitHub Release cho Windows x64 kèm yt-dlp, Deno và FFmpeg trong **tools**. Giải nén cả thư mục này. Rê chuột vào góc trên phải của video để hiện nút **Download**. Extension theo dõi request mạng của tab để bắt HLS (.m3u8), DASH (.mpd) và file video, kể cả player dùng `blob:`/MSE, đọc master playlist để liệt kê độ phân giải. Với YouTube, TikTok, Facebook, Instagram, X, Reddit, Vimeo... Parcel gửi link bài đăng cho yt-dlp. Popup **Media on this page** liệt kê mọi luồng đã bắt và có nút **Download video from this page** làm phương án dự phòng.

## Cập nhật từ bản cũ

Từ 1.2.0 hoặc 1.2.1, tải lại ZIP ở GitHub Releases và chép cả thư mục **tools**. Các trình cập nhật cũ chưa chép FFmpeg. Từ 1.2.2, nút **Update** chép cả ba helper.

Thoát Parcel từ biểu tượng khay (**Exit**), sau đó chép các file của bản mới vào thư mục Parcel cũ. Giữ nguyên thư mục **tools** và vị trí **extension**. Chạy **Build.cmd**, rồi nhấn **Reload** cho Parcel trong `chrome://extensions`. Hàng đợi đã có được giữ trong `%LOCALAPPDATA%\Parcel`.

Nếu video báo **Failed**, đọc lỗi ngay dưới tên file hoặc chọn **… → View error**. Chọn **Settings → Open log** để mở thư mục log và chọn sẵn `Parcel.log` trong Explorer. Log ghi kết nối extension, phản hồi HTTP, lỗi UI và thông báo từ yt-dlp. URL trong log chỉ giữ tên máy chủ. Log hiện tại được xoay vòng ở khoảng 1 MB. Kiểm tra nội dung trước khi chia sẻ vì log vẫn có thể chứa tên hoặc đường dẫn file.

## Sử dụng

- Mặc định tải 3 file cùng lúc (đổi trong **Settings → Downloads at the same time**, 1-5). Kéo tên file đang chờ để sắp xếp. Mỗi dòng có nút nhanh **Pause / Resume / Retry / Show**; khay hệ thống có **Pause all / Resume all**.
- **Ctrl+V** dán link từ clipboard, kéo-thả link vào cửa sổ, **Ctrl+N** mở hộp Add, **Ctrl+F** tìm. Link trang web (không phải file) tự chuyển sang tải video bằng yt-dlp và đặt tên theo tiêu đề video.
- Checkbox, Ctrl+click và Shift+click để chọn file. Dấu **…** hoặc chuột phải mở menu. **Copy** và **Cut** chuyển danh sách file hoàn tất sang clipboard Windows để dán trong Explorer. **Delete** hỗ trợ bỏ khỏi danh sách hoặc đưa file hoàn tất vào Recycle Bin.
- **Add** nhận URL từng dòng hoặc hai cột URL và tên file dán từ bảng tính; hộp Add tự điền link đang có trong clipboard.
- Tải xong hiển thị toast trong Parcel nếu đang có focus. Ở nền, thông báo khay Windows hiện tên file; bấm thông báo để mở vị trí file.
- Khi rời vị trí đã giải nén, hãy tắt/bật lại **Start with Windows** và chạy **Connect to Chrome** để cập nhật đường dẫn. Dữ liệu và hàng đợi nằm trong `%LOCALAPPDATA%\Parcel`.

## Phạm vi bản này

HTTP resume nếu máy chủ xác nhận byte range. **Connections per file** mặc định **Auto**: bắt đầu 4 kết nối (hoặc số tốt nhất lần trước của trang đó), tốc độ ổn định thì thêm 4 (trên 16 thì thêm 8); nhanh thêm từ 10% thì giữ và thử tiếp, dưới 3% thì đóng bớt về số cũ. Link hết hạn giữa chừng: chuột phải → **Change link**, dán link mới cùng file (cùng dung lượng) để tải tiếp phần còn lại. Link bị từ chối (401/403/404/410/451) hoặc bị Cloudflare chặn thì dừng ngay và báo rõ. **Magnet, .torrent, FTP** tải bằng aria2; **eD2k** tải bằng Kelpie; link **Thunder/FlashGet/QQ** tự giải mã. aria2 và Kelpie tự tải (kiểm SHA-256) ở lần đầu dùng loại link đó. Torrent tải xong là dừng, không seed. Bấm link magnet/eD2k/FTP/Thunder trên trang web sẽ gửi thẳng sang Parcel khi bật **Send file downloads to Parcel**. Video dùng yt-dlp (tải 4 fragment song song cho HLS/DASH), ưu tiên H.264/AAC trong MP4 ở cùng độ phân giải. File từ 8 MB trở lên tải bằng nhiều kết nối (Settings → Connections per file, mặc định 4, tối đa 64) nếu máy chủ cho tải từng đoạn; máy chủ từ chối thì tự quay về 1 kết nối. Chưa có giới hạn tốc độ và lập lịch. Video DRM (Netflix, Disney+...) không tải được. Cookie lưu trong hàng đợi được mã hoá DPAPI theo tài khoản Windows và xoá khi tải xong. Biến môi trường `PARCEL_DATA` cho chạy một hồ sơ thử riêng (dữ liệu và hàng đợi tách khỏi bản đang dùng).

## Cập nhật qua GitHub

Nguồn phát hành dự kiến: repo riêng tư `minhhoang140800/Parcel`. Cài [GitHub CLI](https://cli.github.com/) và đăng nhập một lần bằng `gh auth login` trên Windows với tài khoản có quyền đọc repo. Parcel sử dụng phiên CLI, không lưu token.

- Chọn **Settings → Update** trong Parcel hoặc **Update** trong popup extension. Cả hai gọi trình cập nhật của Parcel.
- Trình cập nhật tải bản GitHub Release mới hơn, kiểm tra SHA-256 và version rồi chép app và extension vào đúng thư mục hiện tại. File tải, profile và hàng đợi nằm ngoài gói cập nhật.
- Chrome dùng extension dạng unpacked. Sau khi file extension được cập nhật, nhấn **Reload** trong `chrome://extensions` rồi tải lại các tab video đang mở.
- Khi phát hành bản mới, cập nhật AssemblyVersion, AssemblyFileVersion, phiên bản manifest rồi push lên `main`. Workflow trên GitHub biên dịch Windows và phát hành ZIP cùng checksum dưới tag `vX.Y.Z`. Repo và release phải tồn tại trước khi nút Update tải được.

Trong Settings, số phiên bản nằm ở cuối. Parcel kiểm tra GitHub trước, rồi chỉ hiện **Update / Cancel** khi có bản mới. Parcel giữ cửa sổ mở trong lúc tải và xác minh ZIP. Khi gói sẵn sàng, Parcel đóng để thay file và tự mở lại sau khi cập nhật.
