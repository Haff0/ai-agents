# Link web UAT / Prelive theo client

> Nguồn: bookmark "Nhóm thẻ từ Chrome" của người dùng (export `chrome-tab-groups.html`, 2026-12-15). Chỉ ghi origin, không ghi tài khoản hay mật khẩu. Đăng nhập do người dùng tự làm (ví dụ `ai/tools/web-capture --mode login`). Thiếu hoặc sai thì hỏi người dùng, không đoán host.

| Client | Môi trường | Back office (BO) | Web khách hàng |
|---|---|---|---|
| CADW | UAT | https://bo-cadw-ticketing-uat.ecr-aws.co.uk | Booking website: https://fe-cadw-ticketing-uat.ecr-aws.co.uk |
| CADW | Prelive | https://pre-live-cadw.ecr-aws.co.uk | Booking website: https://cadwticketing-prelive.ecr-aws.co.uk |
| HCC | UAT | https://hampshire-uat.ecr-aws.co.uk | Booking website: https://hampshire-ticketing-uat.ecr-aws.co.uk |
| HCC | Prelive | https://hcc-prelive.ecr-aws.co.uk | Booking website: https://hcc-booking-prelive.ecr-aws.co.uk |
| HCC SAP | UAT | https://sap-hampshire-uat.ecr-aws.co.uk | https://sap-hampshire-ticketing-uat.ecr-aws.co.uk |
| GWR | UAT | https://gwr-uat.ecr-aws.co.uk | |
| GWR | Prelive | https://pre-live-gwr.ecr-aws.co.uk | At Seat: https://aso-pre-live-gwr.ecr-aws.co.uk |
| ONTC | UAT | https://ontc-uat.ecr-aws.co.uk | Food & Drink: https://aso-ontc-uat.ecr-aws.co.uk |
| ONTC | Prelive | https://ontc-prelive.ecr-aws.co.uk | Food & Drink: https://aso-ontc-prelive.ecr-aws.co.uk |
| LNER | UAT | https://uat-lner-bo.ecr-aws.co.uk | At Your Seat: https://uat-lner-online-ordering.ecr-aws.co.uk |
| SCOTRAIL (`sr`) | UAT | https://scotrail-uat.ecr-aws.co.uk | Food & Drink: https://aso-scotrail-uat.ecr-aws.co.uk |
| VIA (Aramark) | UAT | https://aramark-uat.ecr-aws.co.uk | Food & Drink: https://aso-aramark-uat.ecr-aws.co.uk |

Đường dẫn hữu ích trên Booking website membership: `/en/membership/...` (ví dụ `/en/membership/choose-plan/<packageId>`, `/en/membership/registration-process/detail`).
