import type { Metadata } from "next";
import "./globals.css";
import { NavBar } from "./components/NavBar";

export const metadata: Metadata = {
  title: "Bot Binance Futures — Paper",
  description: "Bảng điều khiển bot giao dịch mô phỏng trên nến thật Binance USDⓈ-M Futures.",
};

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="vi">
      <body>
        <NavBar />
        <main className="container">{children}</main>
      </body>
    </html>
  );
}
