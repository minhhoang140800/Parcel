# Parcel 1.2.4 · Windows portable source build

1. Giải nén vào thư mục cố định, ví dụ `C:\Tools\Parcel`.
2. Chạy **Build.cmd**. Script dùng trình biên dịch .NET Framework 4.x của Windows để tạo và mở **Parcel.exe** ngay tại thư mục này. Các lần sau mở **Parcel.exe**. Không cần admin.
3. Trong Chrome, mở `chrome://extensions` → **Developer mode** → **Load unpacked** → chọn thư mục **extension**. Copy **ID** của extension.
4. Trong Parcel, vào **Settings → Connect to Chrome** và nhập ID. Pin extension rồi dùng **Test connection**. Để Parcel chạy trong khay hệ thống. Bạn có thể bật **Start with Windows** để tự chạy sau đăng nhập.
5. Trong popup extension, nhập thư mục riêng cho profile nếu muốn. Bật **Send compatible file downloads to Parcel** để tự tiếp quản các lượt HTTP(S) GET có phản hồi attachment. Các trường hợp còn lại có thể dùng **Download with Parcel** ở menu chuột phải trên link trực tiếp. Phiên bản này không chuyển cookie đăng nhập sang app, nên link phụ thuộc cookie hoặc POST vẫn nên tải qua Chrome.
6. Bản GitHub Release cho Windows x64 kèm yt-dlp, Deno và FFmpeg trong **tools**. Giải nén cả thư mục này. FFmpeg dùng để ghép track hình và tiếng. MP4 trực tiếp có thể tải không cần helper. Rê chuột ở góc trên phải video hoặc mở **Media on this page**. Nút Download trên player hiển thị các độ phân giải MP4 có thể tải. Chọn độ phân giải để đưa video vào hàng đợi.

## Cập nhật từ bản cũ

Từ 1.2.0 hoặc 1.2.1, tải lại ZIP ở GitHub Releases và chép cả thư mục **tools**. Các trình cập nhật cũ chưa chép FFmpeg. Từ 1.2.2, nút **Update** chép cả ba helper.

Thoát Parcel từ biểu tượng khay (**Exit**), sau đó chép các file của bản mới vào thư mục Parcel cũ. Giữ nguyên thư mục **tools** và vị trí **extension**. Chạy **Build.cmd**, rồi nhấn **Reload** cho Parcel trong `chrome://extensions`. Hàng đợi đã có được giữ trong `%LOCALAPPDATA%\Parcel`.

Nếu video báo **Failed**, đọc lỗi ngay dưới tên file hoặc chọn **… → View error**. Chọn **Settings → Open log** để mở thư mục log và chọn sẵn `Parcel.log` trong Explorer. Log ghi kết nối extension, phản hồi HTTP, lỗi UI và thông báo từ yt-dlp. URL trong log chỉ giữ tên máy chủ. Log hiện tại được xoay vòng ở khoảng 1 MB. Kiểm tra nội dung trước khi chia sẻ vì log vẫn có thể chứa tên hoặc đường dẫn file.

## Sử dụng

- Hàng đợi chạy từng lượt, kéo tên file đang chờ để sắp xếp.
- Checkbox, Ctrl+click và Shift+click để chọn file. Dấu **…** hoặc chuột phải mở menu. **Copy** và **Cut** chuyển danh sách file hoàn tất sang clipboard Windows để dán trong Explorer. **Delete** hỗ trợ bỏ khỏi danh sách hoặc đưa file hoàn tất vào Recycle Bin.
- **Add** nhận URL từng dòng hoặc hai cột URL và tên file dán từ bảng tính.
- Tải xong hiển thị toast trong Parcel nếu đang có focus. Ở nền, thông báo khay Windows hiện tên file; bấm thông báo để mở vị trí file.
- Khi rời vị trí đã giải nén, hãy tắt/bật lại **Start with Windows** và chạy **Connect to Chrome** để cập nhật đường dẫn. Dữ liệu và hàng đợi nằm trong `%LOCALAPPDATA%\Parcel`.

## Phạm vi bản này

HTTP tải một kết nối và hỗ trợ resume nếu máy chủ xác nhận byte range phù hợp. Làm mới URL hiện qua nhập URL thay thế. Video dùng helper và chất lượng MP4 tự động. Chia đoạn động, trình chọn chất lượng và quét video theo từng trang chưa có. Thông báo nền dùng API khay Windows, khả năng hiển thị phụ thuộc cài đặt Windows. Gói này chứa mã nguồn và lệnh build; chưa có EXE dựng sẵn hoặc kiểm thử Windows thực tế.

## Cập nhật qua GitHub

Nguồn phát hành dự kiến: repo riêng tư `minhhoang140800/Parcel`. Cài [GitHub CLI](https://cli.github.com/) và đăng nhập một lần bằng `gh auth login` trên Windows với tài khoản có quyền đọc repo. Parcel sử dụng phiên CLI, không lưu token.

- Chọn **Settings → Update** trong Parcel hoặc **Update** trong popup extension. Cả hai gọi trình cập nhật của Parcel.
- Trình cập nhật tải bản GitHub Release mới hơn, kiểm tra SHA-256 và version rồi chép app và extension vào đúng thư mục hiện tại. File tải, profile và hàng đợi nằm ngoài gói cập nhật.
- Chrome dùng extension dạng unpacked. Sau khi file extension được cập nhật, nhấn **Reload** trong `chrome://extensions` rồi tải lại các tab video đang mở.
- Khi phát hành bản mới, cập nhật AssemblyVersion, AssemblyFileVersion, phiên bản manifest rồi push lên `main`. Workflow trên GitHub biên dịch Windows và phát hành ZIP cùng checksum dưới tag `vX.Y.Z`. Repo và release phải tồn tại trước khi nút Update tải được.

Trong Settings, số phiên bản nằm ở cuối. Parcel kiểm tra GitHub trước, rồi chỉ hiện **Update / Cancel** khi có bản mới. Parcel giữ cửa sổ mở trong lúc tải và xác minh ZIP. Khi gói sẵn sàng, Parcel đóng để thay file và tự mở lại sau khi cập nhật.
