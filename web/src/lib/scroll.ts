import { useEffect } from "react";
import { useLocation } from "react-router";

/** Scrolls to the element named in the URL's #hash once the page's data has loaded and that element exists. */
export function useScrollToHash(ready: boolean) {
  const { hash } = useLocation();
  useEffect(() => {
    if (!ready || !hash) return;
    document.getElementById(decodeURIComponent(hash.slice(1)))?.scrollIntoView({ block: "start" });
  }, [ready, hash]);
}
