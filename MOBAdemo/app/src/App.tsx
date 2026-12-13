import { useEffect, useState, type ComponentType } from "react";
import { ShellBars } from "./shell/bars/ShellBars";
import { ShellLayout } from "./shell/layout/ShellLayout";
import { useDemoTheme } from "./shell/theme/useDemoTheme";

export interface AppProps {
    /** Loads the data files the app needs. Injected so the start-up states can be tested. */
    load: () => Promise<void>;
}

type LoadState = "loading" | "ready" | "error";

export function App({ load }: Readonly<AppProps>) {
    const [state, setState] = useState<LoadState>("loading");
    const [Pages, setPages] = useState<ComponentType | null>(null);
    const { theme, toggleTheme } = useDemoTheme();

    useEffect(() => {
        let cancelled = false;
        // The page modules parse their example files when they are imported, so import them here:
        // a broken example file then rejects into the error view instead of leaving a blank page.
        load()
            .then(() => import("./shell/navigation/DemoShell"))
            .then(
                (module) => {
                    if (cancelled) return;
                    setPages(() => module.DemoShell);
                    setState("ready");
                },
                () => {
                    if (!cancelled) setState("error");
                },
            );
        return () => {
            cancelled = true;
        };
    }, [load]);

    return (
        <ShellLayout>
            <ShellBars lightTheme={theme === "light"} onToggleTheme={toggleTheme} loadFailed={state === "error"}>
                {state === "loading" && <output className="app-message">Loading MOBAdemo...</output>}
                {state === "error" && (
                    <div role="alert" className="app-message app-message-error">
                        <p>The demo data could not be loaded. Please reload the page.</p>
                    </div>
                )}
                {state === "ready" && Pages !== null && <Pages />}
            </ShellBars>
        </ShellLayout>
    );
}
