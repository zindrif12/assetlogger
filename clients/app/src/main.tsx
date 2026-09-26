import React from "react";
import ReactDOM from "react-dom/client";
import App from "./App";
import "./styles.css";
import { requestPersistentStorage, startSyncLoop } from "./lib/offline";

requestPersistentStorage();
startSyncLoop();

ReactDOM.createRoot(document.getElementById("root")!).render(<React.StrictMode><App /></React.StrictMode>);
