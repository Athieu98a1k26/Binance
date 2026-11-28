"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";

const links = [
  { href: "/", label: "Bảng điều khiển" },
  { href: "/research", label: "Nghiên cứu" },
  { href: "/backtest", label: "Kiểm thử lịch sử" },
  { href: "/events", label: "Sự kiện" },
];

export function NavBar() {
  const path = usePathname();
  return (
    <nav className="nav">
      <span className="brand">⚡ Bot Futures</span>
      {links.map((l) => (
        <Link key={l.href} href={l.href} className={path === l.href ? "active" : ""}>
          {l.label}
        </Link>
      ))}
    </nav>
  );
}
