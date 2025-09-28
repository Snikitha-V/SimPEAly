"use client"
import React, { useState, useRef } from "react";
import { Upload, FileText, CheckCircle, XCircle, Eye, Trash2 } from "lucide-react";

// Define AmlOpcUaItem type
interface AmlOpcUaItem {
  Identifier: string;
  Name: string;
  Namespace: string;
  DataType: string;
  Value: unknown;
  Access: number;
}

interface MTPFile {
  id: string;
  name: string;
  size: number;
  uploadTime: Date;
  status: "valid" | "invalid" | "parsing";
  nodeCount?: number;
  errorMessage?: string;
  opcUaItems?: AmlOpcUaItem[];
  fileName?: string;
  fileSize?: number;
  identifiers?: string[];
  namespaces?: string[];
  dataTypes?: string[];
}

interface MTPManagerProps {
  onMTPLoaded: (loaded: boolean) => void;
}

const MTPManager: React.FC<MTPManagerProps> = ({ onMTPLoaded }) => {
  const [files, setFiles] = useState<MTPFile[]>([]);
  const [dragActive, setDragActive] = useState(false);
  const [activeFile, setActiveFile] = useState<string | null>(null);
  const [liveNodeCount, setLiveNodeCount] = useState<number | null>(null);
  const fileInputRef = useRef<HTMLInputElement>(null);
  const apiBaseUrl = (process.env.NEXT_PUBLIC_API_BASE_URL ?? "http://localhost:5000").replace(/\/$/, "");

  // Drag handlers
  const handleDrag = (e: React.DragEvent) => {
    e.preventDefault();
    e.stopPropagation();
    setDragActive(e.type === "dragenter" || e.type === "dragover");
  };

  const handleDrop = (e: React.DragEvent) => {
    e.preventDefault();
    e.stopPropagation();
    setDragActive(false);
    handleFiles(Array.from(e.dataTransfer.files));
  };

  const handleFileInput = (e: React.ChangeEvent<HTMLInputElement>) => {
    if (e.target.files) handleFiles(Array.from(e.target.files));
  };

  // Process files
  const handleFiles = async (fileList: File[]) => {
    for (const file of fileList) {
      const newFile: MTPFile = {
        id: Date.now().toString() + Math.random().toString(36),
        name: file.name,
        size: file.size,
        uploadTime: new Date(),
        status: "parsing",
      };
      setFiles((prev: MTPFile[]) => [...prev, newFile]);

      // Check extension
      const isValid = file.name.toLowerCase().endsWith(".aml") || file.name.toLowerCase().endsWith(".mtp");
      if (!isValid) {
        updateFile(newFile.id, { status: "invalid", errorMessage: "Invalid MTP/AML file" });
        continue;
      }

      try {
        const formData = new FormData();
        formData.append("file", file);

  const res = await fetch(`${apiBaseUrl}/api/mtp/upload`, { method: "POST", body: formData });
        if (!res.ok) throw new Error("Failed to parse MTP file");

        const parsedItems: AmlOpcUaItem[] = await res.json();

        const metadata = {
          fileName: file.name,
          fileSize: file.size,
          uploadTime: newFile.uploadTime,
          nodeCount: parsedItems.length,
          identifiers: parsedItems.map((i: AmlOpcUaItem) => i.Identifier),
          namespaces: [...new Set(parsedItems.map((i: AmlOpcUaItem) => i.Namespace))],
          dataTypes: [...new Set(parsedItems.map((i: AmlOpcUaItem) => i.DataType))],
        };

        updateFile(newFile.id, {
          status: "valid",
          opcUaItems: parsedItems,
          errorMessage: undefined,
          ...metadata,
        });
        setActiveFile(newFile.id);
        onMTPLoaded(true);
      } catch (err) {
        console.error(err);
        updateFile(newFile.id, { status: "invalid", errorMessage: "Failed to parse MTP file" });
      }
    }
  };

  // Helpers
  const updateFile = (fileId: string, updates: Partial<MTPFile>) => {
    setFiles((prev: MTPFile[]) => prev.map((f: MTPFile) => (f.id === fileId ? { ...f, ...updates } : f)));
  };

  const removeFile = (fileId: string) => {
    setFiles((prev: MTPFile[]) => prev.filter((f: MTPFile) => f.id !== fileId));
    if (activeFile === fileId) {
      setActiveFile(null);
      onMTPLoaded(false);
    }
  };

  const loadFile = (fileId: string) => {
    setActiveFile(fileId);
    onMTPLoaded(true);
  };

  const formatFileSize = (bytes: number) => {
    if (bytes === 0) return "0 Bytes";
    const k = 1024;
    const sizes = ["Bytes", "KB", "MB", "GB"];
    const i = Math.floor(Math.log(bytes) / Math.log(k));
    return `${(bytes / Math.pow(k, i)).toFixed(2)} ${sizes[i]}`;
  };

  const activeFileData = activeFile ? files.find((f: MTPFile) => f.id === activeFile) : undefined;
  const activeOpcUaItems = activeFileData?.opcUaItems ?? [];

  // Live node count fetcher (reflects current repository, not just uploaded file snapshot)
  React.useEffect(() => {
    if (!activeFile) return;
    let cancelled = false;
    const load = async () => {
      try {
        const res = await fetch(`${apiBaseUrl}/api/opcua/nodes`);
        if (!res.ok) throw new Error('nodes fetch failed');
        const arr = await res.json();
        if (!cancelled) setLiveNodeCount(Array.isArray(arr) ? arr.length : 0);
      } catch {
        if (!cancelled) setLiveNodeCount(null);
      }
    };
    load();
    const interval = setInterval(load, 10000);
    return () => { cancelled = true; clearInterval(interval); };
  }, [activeFile, apiBaseUrl]);

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex items-center justify-between">
        <h2 className="text-3xl font-bold text-slate-900">MTP File Manager</h2>
        <p className="text-slate-600">Upload and manage Module Type Package files</p>
      </div>

      {/* Upload Area */}
      <div
        className={`relative border-2 border-dashed rounded-xl p-8 text-center transition-colors ${
          dragActive ? "border-blue-400 bg-blue-50" : "border-slate-300 bg-slate-50 hover:border-slate-400"
        }`}
        onDragEnter={handleDrag}
        onDragLeave={handleDrag}
        onDragOver={handleDrag}
        onDrop={handleDrop}
      >
        <input
          ref={fileInputRef}
          type="file"
          multiple
          accept=".aml,.mtp"
          onChange={handleFileInput}
          className="absolute inset-0 w-full h-full opacity-0 cursor-pointer"
        />
        <div className="space-y-4">
          <div className="mx-auto w-16 h-16 bg-blue-100 rounded-full flex items-center justify-center">
            <Upload className="w-8 h-8 text-blue-600" />
          </div>
          <p className="text-lg font-medium text-slate-900">Drag and drop MTP/AML files here, or click to browse</p>
          <p className="text-sm text-slate-500 mt-1">Supports .aml and .mtp files</p>
        </div>
      </div>

      {/* File List */}
      {files.length > 0 && (
        <div className="bg-white rounded-xl shadow-sm border border-slate-200">
          <div className="px-6 py-4 border-b border-slate-200">
            <h3 className="text-lg font-semibold text-slate-900">Uploaded Files</h3>
          </div>
          <div className="divide-y divide-slate-200">
            {files.map((file: MTPFile) => (
              <div key={file.id} className="px-6 py-4 flex items-center justify-between">
                <div className="flex items-center space-x-4">
                  <div
                    className={`p-2 rounded-lg ${
                      file.status === "valid"
                        ? "bg-green-100"
                        : file.status === "invalid"
                        ? "bg-red-100"
                        : "bg-blue-100"
                    }`}
                  >
                    <FileText
                      className={`w-5 h-5 ${
                        file.status === "valid"
                          ? "text-green-600"
                          : file.status === "invalid"
                          ? "text-red-600"
                          : "text-blue-600"
                      }`}
                    />
                  </div>
                  <div className="flex-1 min-w-0">
                    <div className="flex items-center space-x-2">
                      <p className="text-sm font-medium text-slate-900 truncate">{file.name}</p>
                      {activeFile === file.id && (
                        <span className="inline-flex items-center px-2 py-1 rounded-full text-xs font-medium bg-green-100 text-green-700">
                          Active
                        </span>
                      )}
                    </div>
                    <div className="flex items-center space-x-4 mt-1">
                      <p className="text-xs text-slate-500">{formatFileSize(file.size)}</p>
                      <p className="text-xs text-slate-500">{file.uploadTime.toLocaleString()}</p>
                      {file.nodeCount && <p className="text-xs text-slate-500">{file.nodeCount} nodes</p>}
                    </div>
                    {file.errorMessage && <p className="text-xs text-red-600 mt-1">{file.errorMessage}</p>}
                  </div>
                </div>

                <div className="flex items-center space-x-2">
                  {file.status === "parsing" && (
                    <div className="animate-spin rounded-full h-5 w-5 border-b-2 border-blue-600"></div>
                  )}
                  {file.status === "valid" && <CheckCircle className="w-5 h-5 text-green-600" />}
                  {file.status === "invalid" && <XCircle className="w-5 h-5 text-red-600" />}
                  <button onClick={() => loadFile(file.id)} className="p-2 text-slate-400 hover:text-blue-600" title="Load MTP">
                    <Eye className="w-4 h-4" />
                  </button>
                  <button onClick={() => removeFile(file.id)} className="p-2 text-slate-400 hover:text-red-600" title="Remove">
                    <Trash2 className="w-4 h-4" />
                  </button>
                </div>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* Active MTP summary (detailed OPC UA item table intentionally removed) */}
      {activeFile && activeOpcUaItems.length > 0 && (
        <div className="bg-white rounded-xl shadow-sm border border-slate-200 p-6">
          <h3 className="text-lg font-semibold text-slate-900 mb-4">Active MTP Summary</h3>
          <div className="grid grid-cols-1 md:grid-cols-3 gap-6 text-sm">
            <div>
              <div className="text-slate-500">File Name</div>
              <div className="font-mono text-slate-900 break-all">{activeFileData?.name}</div>
            </div>
            <div>
              <div className="text-slate-500">File Size</div>
              <div className="font-mono text-slate-900">{formatFileSize(activeFileData?.size ?? 0)}</div>
            </div>
            <div>
              <div className="text-slate-500">Uploaded</div>
              <div className="font-mono text-slate-900">{activeFileData?.uploadTime.toLocaleString()}</div>
            </div>
            <div>
              <div className="text-slate-500">Live Node Count</div>
              <div className="font-mono text-slate-900">{liveNodeCount != null ? liveNodeCount : '—'}</div>
            </div>
            <div>
              <div className="text-slate-500">Namespaces ({new Set(activeOpcUaItems.map(i=>i.Namespace)).size})</div>
              <div className="font-mono text-slate-900 truncate" title={[...new Set(activeOpcUaItems.map(i=>i.Namespace))].join(', ')}>
                {[...new Set(activeOpcUaItems.map(i=>i.Namespace))].slice(0,4).join(', ')}{[...new Set(activeOpcUaItems.map(i=>i.Namespace))].length>4?' …':''}
              </div>
            </div>
            <div>
              <div className="text-slate-500">Data Types ({new Set(activeOpcUaItems.map(i=>i.DataType)).size})</div>
              <div className="font-mono text-slate-900 truncate" title={[...new Set(activeOpcUaItems.map(i=>i.DataType))].join(', ')}>
                {[...new Set(activeOpcUaItems.map(i=>i.DataType))].slice(0,4).join(', ')}{[...new Set(activeOpcUaItems.map(i=>i.DataType))].length>4?' …':''}
              </div>
            </div>
          </div>
          <p className="mt-6 text-xs text-slate-500">Detailed OPC UA item listing hidden in MTP Manager. View and edit live items in the OPC UA Address Space panel instead.</p>
        </div>
      )}
    </div>
  );
};

export default MTPManager;
